using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using optimizerDuck.SudModules.Diagnostics.Models;

namespace optimizerDuck.SudModules.Diagnostics.Services;

/// <summary>
///     Detects visual customization apps that can lose transparency, animations, or background
///     execution when certain optimizations are applied.
/// </summary>
public sealed class VisualAppShieldService
{
    public const string DisableVisualEffectsId = "A3D1E8F2-7B4C-4A5D-9E62-8F3A1B7C4D59";
    public const string DisableBackgroundAppsId = "648EC19A-FDA5-4607-8A7C-148B8B05FB4C";

    private static readonly ProtectedAppDefinition[] KnownApps =
    [
        new(
            "TranslucentTB",
            ["TranslucentTB"],
            "TranslucentTB",
            [DisableVisualEffectsId, DisableBackgroundAppsId],
            "Pode perder a transparência da barra de tarefas e deixar de executar em segundo plano."
        ),
        new(
            "Rainmeter",
            ["Rainmeter"],
            "Rainmeter",
            [DisableVisualEffectsId],
            "Skins com transparência, desfoque ou sombras podem perder o efeito visual."
        ),
        new(
            "TrafficMonitor",
            ["TrafficMonitor"],
            "TrafficMonitor",
            [DisableVisualEffectsId],
            "A barra flutuante e o painel na barra de tarefas podem perder transparência e acabamento visual."
        ),
        new(
            "Wallpaper Engine",
            ["wallpaper64", "wallpaper32"],
            "Wallpaper Engine",
            [DisableVisualEffectsId],
            "Desativar efeitos visuais do Windows pode interferir na aparência dos papéis de parede animados."
        ),
        new(
            "StartAllBack",
            ["StartAllBackCfg"],
            "StartAllBack",
            [DisableVisualEffectsId],
            "Menus e barra de tarefas personalizados podem perder transparência, sombras e animações."
        ),
    ];

    private static readonly (RegistryKey Hive, string SubKey)[] UninstallRoots =
    [
        (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (
            Registry.LocalMachine,
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        ),
        (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
    ];

    private readonly Func<IReadOnlyCollection<string>> _getRunningProcessNames;
    private readonly Func<IReadOnlyCollection<string>> _getInstalledDisplayNames;

    /// <summary>
    ///     Initializes a new instance using live process, registry, and package enumeration.
    /// </summary>
    public VisualAppShieldService()
        : this(ReadRunningProcessNames, ReadInstalledDisplayNames) { }

    internal VisualAppShieldService(
        Func<IReadOnlyCollection<string>> getRunningProcessNames,
        Func<IReadOnlyCollection<string>> getInstalledDisplayNames
    )
    {
        ArgumentNullException.ThrowIfNull(getRunningProcessNames);
        ArgumentNullException.ThrowIfNull(getInstalledDisplayNames);
        _getRunningProcessNames = getRunningProcessNames;
        _getInstalledDisplayNames = getInstalledDisplayNames;
    }

    /// <summary>
    ///     Returns all known visual customization apps currently running or installed on the host.
    /// </summary>
    public IReadOnlyList<VisualAppMatch> DetectProtectedApps()
    {
        var runningProcesses = new HashSet<string>(
            _getRunningProcessNames(),
            StringComparer.OrdinalIgnoreCase
        );
        var installedNames = _getInstalledDisplayNames();

        var matches = new List<VisualAppMatch>();
        foreach (var app in KnownApps)
        {
            var matchedProcess = app.ProcessNames.FirstOrDefault(runningProcesses.Contains);
            var isRunning = matchedProcess is not null;
            var isInstalled = installedNames.Any(name =>
                !string.IsNullOrWhiteSpace(name)
                && name.Contains(app.DisplayMatch, StringComparison.OrdinalIgnoreCase)
            );

            if (!isRunning && !isInstalled)
                continue;

            matches.Add(
                new VisualAppMatch(
                    app.AppName,
                    matchedProcess ?? app.ProcessNames[0],
                    isRunning,
                    isInstalled,
                    app.ImpactSummary
                )
            );
        }

        return matches;
    }

    /// <summary>
    ///     Returns <see langword="true"/> when the specified optimization ID is guarded by the
    ///     visual app shield and requires live process/package checks before applying.
    /// </summary>
    public bool IsProtectedOptimization(string? optimizationId) =>
        NormalizeProtectedId(optimizationId) is not null;

    /// <summary>
    ///     Evaluates whether applying the given optimization should trigger a protective visual
    ///     app confirmation dialog.
    /// </summary>
    public VisualShieldAlert? EvaluateProtection(string? optimizationId)
    {
        var normalizedId = NormalizeProtectedId(optimizationId);
        if (normalizedId is null)
            return null;

        var affectedDefinitions = KnownApps
            .Where(app =>
                app.AffectedOptimizationIds.Contains(normalizedId, StringComparer.OrdinalIgnoreCase)
            )
            .Select(app => app.AppName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var affectedApps = DetectProtectedApps()
            .Where(match => affectedDefinitions.Contains(match.AppName))
            .ToList();

        if (affectedApps.Count == 0)
            return null;

        var appNames = string.Join(", ", affectedApps.Select(app => app.AppName));
        var isVisualEffects = string.Equals(
            normalizedId,
            DisableVisualEffectsId,
            StringComparison.OrdinalIgnoreCase
        );

        var warningTitle = isVisualEffects
            ? "Escudo de Apps Visuais: efeitos visuais"
            : "Escudo de Apps Visuais: apps em segundo plano";

        var warningMessage = isVisualEffects
            ? $"Detectamos os seguintes apps visuais neste PC: {appNames}. Desativar os efeitos visuais pode quebrar transparências, sombras ou animações desses aplicativos."
            : $"Detectamos os seguintes apps visuais neste PC: {appNames}. Desativar aplicativos em segundo plano pode impedir que eles continuem ativos ou iniciem corretamente.";

        return new VisualShieldAlert(optimizationId!, affectedApps, warningTitle, warningMessage);
    }

    private static string? NormalizeProtectedId(string? optimizationId)
    {
        if (string.IsNullOrWhiteSpace(optimizationId))
            return null;

        if (string.Equals(optimizationId, DisableVisualEffectsId, StringComparison.OrdinalIgnoreCase))
            return DisableVisualEffectsId;

        if (
            string.Equals(
                optimizationId,
                DisableBackgroundAppsId,
                StringComparison.OrdinalIgnoreCase
            )
        )
            return DisableBackgroundAppsId;

        return null;
    }

    private static IReadOnlyCollection<string> ReadRunningProcessNames()
    {
        var names = new List<string>();
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return names;
        }

        foreach (var process in processes)
        {
            try
            {
                names.Add(process.ProcessName);
            }
            catch
            {
                // Ignore processes that exited or denied access during enumeration.
            }
            finally
            {
                process.Dispose();
            }
        }

        return names;
    }

    private static IReadOnlyCollection<string> ReadInstalledDisplayNames()
    {
        var names = new List<string>();

        foreach (var (hive, subKeyPath) in UninstallRoots)
        {
            try
            {
                using var rootKey = hive.OpenSubKey(subKeyPath);
                if (rootKey is null)
                    continue;

                foreach (var childName in rootKey.GetSubKeyNames())
                {
                    try
                    {
                        using var childKey = rootKey.OpenSubKey(childName);
                        if (childKey?.GetValue("DisplayName") is string displayName
                            && !string.IsNullOrWhiteSpace(displayName))
                        {
                            names.Add(displayName);
                        }
                    }
                    catch
                    {
                        // Ignore inaccessible uninstall entries.
                    }
                }
            }
            catch
            {
                // Ignore inaccessible registry hives or missing keys.
            }
        }

        try
        {
            var localAppData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData
            );
            var packagesDir = Path.Combine(localAppData, "Packages");
            if (Directory.Exists(packagesDir))
            {
                foreach (var directory in Directory.EnumerateDirectories(packagesDir))
                {
                    var folderName = Path.GetFileName(directory);
                    if (!string.IsNullOrWhiteSpace(folderName))
                        names.Add(folderName);
                }
            }
        }
        catch
        {
            // Ignore missing permissions or unreadable Store package folders.
        }

        return names;
    }

    private sealed record ProtectedAppDefinition(
        string AppName,
        string[] ProcessNames,
        string DisplayMatch,
        string[] AffectedOptimizationIds,
        string ImpactSummary
    );
}
