using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using optimizerDuck.SudModules.Nvidia.Models;

namespace optimizerDuck.SudModules.Nvidia.Services;

/// <summary>Metadata and candidate install paths for a curated lightweight/eSports title.</summary>
public sealed record KnownGameDefinition(
    string GameId,
    string DisplayName,
    string DefaultProfileName,
    string ExecutableName,
    IReadOnlyList<string> RelativeCandidatePaths
);

/// <summary>Discovered or user-added game executable paired with its current NVDRS power state.</summary>
public sealed record DetectedGameProfile(
    string GameId,
    string DisplayName,
    string ProfileName,
    string ExecutableName,
    string ExecutablePath,
    NvDrsPowerMode CurrentPowerMode,
    bool HasUndoBaseline
);

/// <summary>
/// Discovers supported DX11/eSports games and manages per-game NVDRS maximum performance profiles
/// while ensuring the NVIDIA global power management mode remains at Normal (<c>OptimalPower</c>).
/// </summary>
public sealed partial class NvidiaProfileService
{
    private const string UnavailableError = "NVIDIA Driver Settings (NVAPI) is not available.";

    private readonly INvApiDrsClient _drsClient;

    /// <summary>Curated catalog of lightweight DX11 and eSports titles.</summary>
    public static IReadOnlyList<KnownGameDefinition> KnownGames { get; } =
    [
        new(
            "LeagueOfLegends",
            "League of Legends",
            "League of Legends",
            @"Game\League of Legends.exe",
            [
                Path.Combine("Riot Games", "League of Legends", "Game", "League of Legends.exe"),
                Path.Combine("League of Legends", "Game", "League of Legends.exe"),
                Path.Combine("Game", "League of Legends.exe"),
            ]
        ),
        new(
            "Valorant",
            "VALORANT",
            "VALORANT",
            "VALORANT-Win64-Shipping.exe",
            [
                Path.Combine(
                    "Riot Games",
                    "VALORANT",
                    "live",
                    "ShooterGame",
                    "Binaries",
                    "Win64",
                    "VALORANT-Win64-Shipping.exe"
                ),
                Path.Combine(
                    "VALORANT",
                    "live",
                    "ShooterGame",
                    "Binaries",
                    "Win64",
                    "VALORANT-Win64-Shipping.exe"
                ),
                Path.Combine("ShooterGame", "Binaries", "Win64", "VALORANT-Win64-Shipping.exe"),
            ]
        ),
        new(
            "CounterStrike2",
            "Counter-Strike 2",
            "Counter-Strike 2",
            "cs2.exe",
            [
                Path.Combine(
                    "steamapps",
                    "common",
                    "Counter-Strike Global Offensive",
                    "game",
                    "bin",
                    "win64",
                    "cs2.exe"
                ),
                Path.Combine(
                    "Counter-Strike Global Offensive",
                    "game",
                    "bin",
                    "win64",
                    "cs2.exe"
                ),
            ]
        ),
        new(
            "Fortnite",
            "Fortnite",
            "Fortnite",
            "FortniteClient-Win64-Shipping.exe",
            [
                Path.Combine(
                    "Epic Games",
                    "Fortnite",
                    "FortniteGame",
                    "Binaries",
                    "Win64",
                    "FortniteClient-Win64-Shipping.exe"
                ),
                Path.Combine(
                    "Fortnite",
                    "FortniteGame",
                    "Binaries",
                    "Win64",
                    "FortniteClient-Win64-Shipping.exe"
                ),
                Path.Combine("FortniteGame", "Binaries", "Win64", "FortniteClient-Win64-Shipping.exe"),
            ]
        ),
        new(
            "RocketLeague",
            "Rocket League",
            "Rocket League",
            "RocketLeague.exe",
            [
                Path.Combine("Epic Games", "rocketleague", "Binaries", "Win64", "RocketLeague.exe"),
                Path.Combine("rocketleague", "Binaries", "Win64", "RocketLeague.exe"),
                Path.Combine("Binaries", "Win64", "RocketLeague.exe"),
                Path.Combine(
                    "steamapps",
                    "common",
                    "rocketleague",
                    "Binaries",
                    "Win64",
                    "RocketLeague.exe"
                ),
                Path.Combine("Rocket League", "Binaries", "Win64", "RocketLeague.exe"),
            ]
        ),
        new(
            "ApexLegends",
            "Apex Legends",
            "Apex Legends",
            "r5apex.exe",
            [
                Path.Combine("steamapps", "common", "Apex Legends", "r5apex.exe"),
                Path.Combine("Apex Legends", "r5apex.exe"),
                Path.Combine("EA Games", "Apex", "r5apex.exe"),
                Path.Combine("Apex", "r5apex.exe"),
                Path.Combine("Origin Games", "Apex", "r5apex.exe"),
            ]
        ),
        new(
            "Overwatch2",
            "Overwatch 2",
            "Overwatch 2",
            "Overwatch.exe",
            [
                Path.Combine("Overwatch", "_retail_", "Overwatch.exe"),
                Path.Combine("steamapps", "common", "Overwatch", "Overwatch.exe"),
                Path.Combine("Overwatch", "Overwatch.exe"),
                Path.Combine("Battle.net", "Overwatch", "_retail_", "Overwatch.exe"),
            ]
        ),
    ];

    /// <summary>Initializes the profile service with an <see cref="INvApiDrsClient"/>.</summary>
    public NvidiaProfileService(INvApiDrsClient drsClient)
    {
        ArgumentNullException.ThrowIfNull(drsClient);
        _drsClient = drsClient;
    }

    /// <summary>Parses Steam library folder paths from <c>libraryfolders.vdf</c> text.</summary>
    public static IReadOnlyList<string> ParseSteamLibraryPaths(string? libraryFoldersVdfContent)
    {
        if (string.IsNullOrWhiteSpace(libraryFoldersVdfContent))
        {
            return [];
        }

        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in SteamLibraryPathRegex().Matches(libraryFoldersVdfContent))
        {
            var raw = match.Groups[1].Value;
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var unescaped = raw
                .Replace(@"\\", @"\", StringComparison.Ordinal)
                .Replace(@"\""", "\"", StringComparison.Ordinal)
                .Trim();

            if (!string.IsNullOrWhiteSpace(unescaped) && seen.Add(unescaped))
            {
                results.Add(unescaped);
            }
        }

        return results;
    }

    /// <summary>
    /// Collects existing Steam, Riot Games, Epic Games, Program Files, and fixed-drive roots for
    /// game discovery without throwing on missing manifests or inaccessible drives.
    /// </summary>
    public static IReadOnlyList<string> GetDefaultSearchRoots()
    {
        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfDirectoryExists(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return;
            }

            try
            {
                var full = Path.GetFullPath(candidate.Trim());
                if (Directory.Exists(full) && seen.Add(full))
                {
                    roots.Add(full);
                }
            }
            catch
            {
                // Ignore invalid or inaccessible paths.
            }
        }

        CollectSteamRoots(AddIfDirectoryExists);
        CollectRiotRoots(AddIfDirectoryExists);
        CollectEpicRoots(AddIfDirectoryExists);

        AddIfDirectoryExists(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        AddIfDirectoryExists(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                {
                    continue;
                }

                var driveRoot = drive.RootDirectory.FullName;
                AddIfDirectoryExists(driveRoot);
                AddIfDirectoryExists(Path.Combine(driveRoot, "Games"));
                AddIfDirectoryExists(Path.Combine(driveRoot, "Riot Games"));
                AddIfDirectoryExists(Path.Combine(driveRoot, "SteamLibrary"));
                AddIfDirectoryExists(Path.Combine(driveRoot, "Epic Games"));
                AddIfDirectoryExists(Path.Combine(driveRoot, "Program Files"));
                AddIfDirectoryExists(Path.Combine(driveRoot, "Program Files (x86)"));
            }
        }
        catch
        {
            // Ignore drive enumeration failures.
        }

        return roots;
    }

    /// <summary>Maps an NVDRS <c>PreferredPstate</c> read result to <see cref="NvDrsPowerMode"/>.</summary>
    public static NvDrsPowerMode MapDwordToPowerMode(NvDrsDwordReadResult readResult)
    {
        if (!readResult.Found)
        {
            return NvDrsPowerMode.Unknown;
        }

        return readResult.Value switch
        {
            NvApiDrsConstants.PreferredPstatePreferMax => NvDrsPowerMode.PreferMaxPerformance,
            NvApiDrsConstants.PreferredPstateOptimalPower => NvDrsPowerMode.Normal,
            NvApiDrsConstants.PreferredPstateAdaptive => NvDrsPowerMode.Adaptive,
            _ => NvDrsPowerMode.Unknown,
        };
    }

    /// <summary>Reads the current global (base) NVIDIA power management mode.</summary>
    public NvDrsPowerMode ReadGlobalPowerMode()
    {
        var read = _drsClient.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId);
        return MapDwordToPowerMode(read);
    }

    /// <summary>
    /// Scans <paramref name="searchRoots"/> for installed titles from <see cref="KnownGames"/>
    /// and pairs each match with its current NVDRS power mode and persisted undo state.
    /// </summary>
    public IReadOnlyList<DetectedGameProfile> DiscoverInstalledGames(
        IReadOnlyList<string> searchRoots,
        string? undoStorePath = null
    )
    {
        ArgumentNullException.ThrowIfNull(searchRoots);

        var storePath = ResolveUndoStorePath(undoStorePath);
        var undoState = NvidiaUndoStore.Load(storePath);
        var normalizedRoots = NormalizeRoots(searchRoots);
        var detected = new List<DetectedGameProfile>();

        foreach (var game in KnownGames)
        {
            var executablePath = FindFirstExecutable(game, normalizedRoots);
            if (executablePath is null)
            {
                continue;
            }

            var currentRead = _drsClient.ReadAppDwordSetting(
                game.DefaultProfileName,
                game.ExecutableName,
                NvApiDrsConstants.PreferredPstateId
            );

            detected.Add(
                new DetectedGameProfile(
                    game.GameId,
                    game.DisplayName,
                    game.DefaultProfileName,
                    game.ExecutableName,
                    executablePath,
                    MapDwordToPowerMode(currentRead),
                    undoState.GameProfiles.ContainsKey(game.GameId)
                )
            );
        }

        return detected;
    }

    /// <summary>
    /// Validates a user-selected <c>.exe</c> path and constructs a reversible
    /// <see cref="DetectedGameProfile"/> for per-game power tuning.
    /// </summary>
    public DetectedGameProfile CreateCustomGameProfile(
        string executableFullPath,
        string? undoStorePath = null
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executableFullPath);

        var fullPath = Path.GetFullPath(executableFullPath.Trim());
        var fileName = Path.GetFileName(fullPath);
        if (
            string.IsNullOrWhiteSpace(fileName)
            || !fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        )
        {
            throw new ArgumentException(
                "Executable path must point to a .exe file.",
                nameof(executableFullPath)
            );
        }

        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Executable file was not found.", fullPath);
        }

        var storePath = ResolveUndoStorePath(undoStorePath);
        var undoState = NvidiaUndoStore.Load(storePath);

        string gameId;
        string displayName;
        string profileName;
        string executableName;
        if (FindKnownGameByExecutablePath(fullPath, fileName) is { } knownGame)
        {
            gameId = knownGame.GameId;
            displayName = knownGame.DisplayName;
            profileName = knownGame.DefaultProfileName;
            executableName = knownGame.ExecutableName;
        }
        else
        {
            displayName = Path.GetFileNameWithoutExtension(fileName);
            gameId = $"custom:{fileName}";
            profileName = displayName;
            executableName = fileName;
        }

        var currentRead = _drsClient.ReadAppDwordSetting(
            profileName,
            executableName,
            NvApiDrsConstants.PreferredPstateId
        );

        return new DetectedGameProfile(
            gameId,
            displayName,
            profileName,
            executableName,
            fullPath,
            MapDwordToPowerMode(currentRead),
            undoState.GameProfiles.ContainsKey(gameId)
        );
    }

    /// <summary>
    /// Ensures the global NVIDIA profile power management mode is set to Normal
    /// (<see cref="NvApiDrsConstants.PreferredPstateOptimalPower"/>) and persists the prior
    /// global baseline first-write-wins.
    /// </summary>
    public bool EnsureGlobalPowerNormal(out string? error, string? undoStorePath = null)
    {
        if (!_drsClient.IsAvailable)
        {
            error = UnavailableError;
            return false;
        }

        var storePath = ResolveUndoStorePath(undoStorePath);
        var previous = _drsClient.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId);
        if (
            previous.Found
            && previous.Value == NvApiDrsConstants.PreferredPstateOptimalPower
        )
        {
            error = null;
            return true;
        }

        var settings = new Dictionary<uint, uint>
        {
            [NvApiDrsConstants.PreferredPstateId] = NvApiDrsConstants.PreferredPstateOptimalPower,
        };
        if (!_drsClient.WriteGlobalDwordSettings(settings, out error))
        {
            return false;
        }

        var previousBackup = ToBackup(previous);
        try
        {
            NvidiaUndoStore.PersistGlobalBaseline(
                storePath,
                NvApiDrsConstants.PreferredPstateId,
                previousBackup
            );
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            string? rollbackError;
            var rolledBack = previousBackup.Existed
                ? _drsClient.WriteGlobalDwordSettings(
                    new Dictionary<uint, uint>
                    {
                        [NvApiDrsConstants.PreferredPstateId] = previousBackup.Value,
                    },
                    out rollbackError
                )
                : _drsClient.RestoreGlobalSettingsDefault(
                    [NvApiDrsConstants.PreferredPstateId],
                    out rollbackError
                );

            error = rolledBack
                ? $"Failed to persist global power undo baseline ({ex.Message}); global power setting was rolled back."
                : $"Failed to persist global power undo baseline ({ex.Message}), and NVDRS rollback failed ({rollbackError ?? "unknown error"}).";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>
    /// Enforces global Normal power mode first, then applies <c>PreferMaxPerformance</c> to the
    /// specified game executable and records its baseline first-write-wins.
    /// </summary>
    public bool ApplyGameMaxPerformance(
        DetectedGameProfile game,
        out string? error,
        string? undoStorePath = null
    )
    {
        ArgumentNullException.ThrowIfNull(game);

        if (!_drsClient.IsAvailable)
        {
            error = UnavailableError;
            return false;
        }

        var storePath = ResolveUndoStorePath(undoStorePath);
        if (!EnsureGlobalPowerNormal(out error, storePath))
        {
            return false;
        }

        var mutation = _drsClient.ApplyAppDwordSetting(
            game.ProfileName,
            game.ExecutableName,
            game.DisplayName,
            NvApiDrsConstants.PreferredPstateId,
            NvApiDrsConstants.PreferredPstatePreferMax
        );

        if (!mutation.Succeeded)
        {
            error =
                mutation.ErrorMessage
                ?? $"Failed to apply max performance power mode for {game.DisplayName}.";
            return false;
        }

        try
        {
            NvidiaUndoStore.PersistGameBaseline(
                storePath,
                game.GameId,
                new NvDrsGameProfileBackup(
                    game.ProfileName,
                    game.ExecutableName,
                    ToBackup(mutation.PreviousPowerSetting)
                )
            );
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var rolledBack = _drsClient.RevertAppDwordSetting(
                game.ProfileName,
                game.ExecutableName,
                NvApiDrsConstants.PreferredPstateId,
                mutation.PreviousPowerSetting,
                out var rollbackError
            );

            error = rolledBack
                ? $"Failed to persist undo baseline for {game.DisplayName} ({ex.Message}); game profile setting was rolled back."
                : $"Failed to persist undo baseline for {game.DisplayName} ({ex.Message}), and NVDRS rollback failed ({rollbackError ?? "unknown error"}).";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>
    /// Reverts the per-game power setting to its persisted undo baseline and removes the key
    /// from the undo store only after NVDRS revert succeeds.
    /// </summary>
    public bool RevertGamePowerMode(
        string gameId,
        out string? error,
        string? undoStorePath = null
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);

        if (!_drsClient.IsAvailable)
        {
            error = UnavailableError;
            return false;
        }

        var storePath = ResolveUndoStorePath(undoStorePath);
        NvidiaUndoState undoState;
        try
        {
            undoState = NvidiaUndoStore.LoadStrict(storePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"Failed to read NVIDIA undo store: {ex.Message}";
            return false;
        }

        if (!undoState.GameProfiles.TryGetValue(gameId, out var backup))
        {
            error = $"No persisted undo baseline found for '{gameId}'.";
            return false;
        }

        var previousSetting = new NvDrsDwordReadResult(
            backup.PreviousPowerSetting.Existed,
            IsPredefined: false,
            backup.PreviousPowerSetting.Value
        );

        if (
            !_drsClient.RevertAppDwordSetting(
                backup.ProfileName,
                backup.ExecutableName,
                NvApiDrsConstants.PreferredPstateId,
                previousSetting,
                out error
            )
        )
        {
            return false;
        }

        try
        {
            NvidiaUndoStore.RemoveGameKey(storePath, gameId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"Failed to update NVIDIA undo store after revert: {ex.Message}";
            return false;
        }

        error = null;
        return true;
    }

    private static KnownGameDefinition? FindKnownGameByExecutablePath(
        string fullPath,
        string fileName
    )
    {
        foreach (var game in KnownGames)
        {
            var normalizedTarget = game
                .ExecutableName.Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);

            if (normalizedTarget.Contains(Path.DirectorySeparatorChar))
            {
                if (
                    fullPath.EndsWith(
                        Path.DirectorySeparatorChar + normalizedTarget,
                        StringComparison.OrdinalIgnoreCase
                    )
                    || fullPath.Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase)
                )
                {
                    return game;
                }
            }
            else if (fileName.Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return game;
            }
        }

        return null;
    }

    private static string ResolveUndoStorePath(string? undoStorePath) =>
        string.IsNullOrWhiteSpace(undoStorePath) ? NvidiaUndoStore.DefaultStorePath : undoStorePath;

    private static NvDrsSettingBackup ToBackup(NvDrsDwordReadResult readResult) =>
        new(readResult.Found && !readResult.IsPredefined, readResult.Value);

    private static List<string> NormalizeRoots(IReadOnlyList<string> searchRoots)
    {
        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in searchRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            try
            {
                var full = Path.GetFullPath(root.Trim());
                if (Directory.Exists(full) && seen.Add(full))
                {
                    normalized.Add(full);
                }
            }
            catch
            {
                // Skip invalid root entries.
            }
        }

        return normalized;
    }

    private static string? FindFirstExecutable(
        KnownGameDefinition game,
        IReadOnlyList<string> searchRoots
    )
    {
        foreach (var root in searchRoots)
        {
            foreach (var relativePath in game.RelativeCandidatePaths)
            {
                var candidate = Path.Combine(root, relativePath);
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
        }

        return null;
    }

    private static void CollectSteamRoots(Action<string?> addRoot)
    {
        var steamInstallRoots = new List<string?>
        {
            ReadRegistryString(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
            ReadRegistryString(
                Registry.LocalMachine,
                @"SOFTWARE\WOW6432Node\Valve\Steam",
                "InstallPath"
            ),
            ReadRegistryString(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Steam"
            ),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Steam"
            ),
        };

        foreach (var steamRoot in steamInstallRoots)
        {
            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                continue;
            }

            addRoot(steamRoot);

            string[] vdfCandidates =
            [
                Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"),
                Path.Combine(steamRoot, "config", "libraryfolders.vdf"),
            ];

            foreach (var vdfPath in vdfCandidates)
            {
                try
                {
                    if (!File.Exists(vdfPath))
                    {
                        continue;
                    }

                    var content = File.ReadAllText(vdfPath);
                    foreach (var libraryPath in ParseSteamLibraryPaths(content))
                    {
                        addRoot(libraryPath);
                    }
                }
                catch
                {
                    // Ignore unreadable Steam manifests.
                }
            }
        }
    }

    private static void CollectRiotRoots(Action<string?> addRoot)
    {
        var programData = Environment.GetFolderPath(
            Environment.SpecialFolder.CommonApplicationData
        );
        var riotInstallsPath = Path.Combine(programData, "Riot Games", "RiotClientInstalls.json");
        try
        {
            if (File.Exists(riotInstallsPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(riotInstallsPath));
                if (
                    doc.RootElement.TryGetProperty("associated_client", out var associatedClient)
                    && associatedClient.ValueKind == JsonValueKind.Object
                )
                {
                    foreach (var entry in associatedClient.EnumerateObject())
                    {
                        var installDir = entry.Name;
                        addRoot(installDir);
                        addRoot(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(installDir)));
                    }
                }
            }
        }
        catch
        {
            // Ignore malformed or missing RiotClientInstalls.json.
        }
    }

    private static void CollectEpicRoots(Action<string?> addRoot)
    {
        var programData = Environment.GetFolderPath(
            Environment.SpecialFolder.CommonApplicationData
        );
        var manifestsDir = Path.Combine(
            programData,
            "Epic",
            "EpicGamesLauncher",
            "Data",
            "Manifests"
        );

        try
        {
            if (Directory.Exists(manifestsDir))
            {
                foreach (var manifestFile in Directory.EnumerateFiles(manifestsDir, "*.item"))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(manifestFile));
                        if (
                            doc.RootElement.TryGetProperty("InstallLocation", out var installProp)
                            && installProp.ValueKind == JsonValueKind.String
                        )
                        {
                            var installLocation = installProp.GetString();
                            addRoot(installLocation);
                            addRoot(
                                Path.GetDirectoryName(
                                    Path.TrimEndingDirectorySeparator(installLocation ?? string.Empty)
                                )
                            );
                        }
                    }
                    catch
                    {
                        // Ignore unreadable individual manifest files.
                    }
                }
            }
        }
        catch
        {
            // Ignore inaccessible Epic manifests folder.
        }
    }

    private static string? ReadRegistryString(
        RegistryKey root,
        string subKeyPath,
        string valueName
    )
    {
        try
        {
            using var key = root.OpenSubKey(subKeyPath);
            return key?.GetValue(valueName) as string;
        }
        catch
        {
            return null;
        }
    }

    [GeneratedRegex(
        """
        "path"\s+"((?:\\.|[^"\\])*)"
        """,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex SteamLibraryPathRegex();
}
