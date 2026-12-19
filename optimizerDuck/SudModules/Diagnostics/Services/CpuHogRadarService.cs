using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.TaskScheduler;
using optimizerDuck.Common.Helpers;
using optimizerDuck.Domain.Optimizations.Models.Services;
using optimizerDuck.SudModules.Diagnostics.Models;
using Task = System.Threading.Tasks.Task;
using ScheduledTask = Microsoft.Win32.TaskScheduler.Task;

namespace optimizerDuck.SudModules.Diagnostics.Services;

/// <summary>
///     Detects curated background services and scheduled tasks known to waste CPU cycles, manages
///     reversible disable/revert operations with first-write-wins undo persistence, and flags
///     duplicate utilities, conflicting antivirus products, and overlapping RGB suites.
/// </summary>
public sealed partial class CpuHogRadarService
{
    private const string ServicesRegistryRoot = @"SYSTEM\CurrentControlSet\Services";

    private static readonly Lock _storeLock = new();
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    private static readonly (RegistryKey Hive, string SubKey)[] UninstallRoots =
    [
        (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (
            Registry.LocalMachine,
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        ),
        (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
    ];

    private static readonly CpuHogDefinition[] KnownHogs =
    [
        new(
            "svc:ESRV_SVC_QUEENCREEK",
            "Intel Energy Server / Telemetry",
            CpuHogTargetKind.WindowsService,
            "ESRV_SVC_QUEENCREEK",
            "Telemetria Intel",
            "Coleta contínua de métricas de energia e uso de CPU em segundo plano."
        ),
        new(
            "svc:IntelCollectorService",
            "Intel Collector Service",
            CpuHogTargetKind.WindowsService,
            "IntelCollectorService",
            "Telemetria Intel",
            "Serviço auxiliar de coleta e envio de telemetria Intel."
        ),
        new(
            "svc:IntelTelemetryAgent",
            "Intel Telemetry Agent",
            CpuHogTargetKind.WindowsService,
            "IntelTelemetryAgent",
            "Telemetria Intel",
            "Agente de telemetria que pode consumir CPU periodicamente em segundo plano."
        ),
        new(
            "svc:Razer Chroma SDK Server",
            "Razer Chroma SDK Server",
            CpuHogTargetKind.WindowsService,
            "Razer Chroma SDK Server",
            "Periféricos / RGB",
            "Servidor de integração RGB que permanece ativo mesmo sem jogos compatíveis."
        ),
        new(
            "svc:Razer Chroma SDK Service",
            "Razer Chroma SDK Service",
            CpuHogTargetKind.WindowsService,
            "Razer Chroma SDK Service",
            "Periféricos / RGB",
            "Serviço de efeitos Chroma que adiciona carga constante em segundo plano."
        ),
        new(
            "svc:ArmourySocketServer",
            "ASUS Armoury Crate Socket Server",
            CpuHogTargetKind.WindowsService,
            "ArmourySocketServer",
            "Bloatware Fabricante",
            "Ponte de comunicação do Armoury Crate frequentemente responsável por picos de CPU."
        ),
        new(
            "task:USER_ESRV_SVC_QUEENCREEK",
            "Tarefa Intel Telemetry",
            CpuHogTargetKind.ScheduledTask,
            "USER_ESRV_SVC_QUEENCREEK",
            "Telemetria Intel",
            "Tarefa agendada que reinicia a coleta de telemetria de energia da Intel."
        ),
        new(
            "task:P508PowerAgent_sdk",
            "ASUS Armoury Power Agent",
            CpuHogTargetKind.ScheduledTask,
            "P508PowerAgent_sdk",
            "Bloatware Fabricante",
            "Agente de energia do Armoury Crate executado automaticamente em segundo plano."
        ),
        new(
            "task:AcPowerNotification",
            "ASUS Armoury Power Notification",
            CpuHogTargetKind.ScheduledTask,
            "AcPowerNotification",
            "Bloatware Fabricante",
            "Notificador de energia do Armoury Crate desnecessário fora da suíte ASUS."
        ),
        new(
            "task:Opera GX scheduled Autoupdate",
            "Opera GX Auto-Update",
            CpuHogTargetKind.ScheduledTask,
            "Opera GX scheduled Autoupdate",
            "Atualizador em Fundo",
            "Tarefa periódica de atualização em segundo plano do navegador Opera GX."
        ),
    ];

    private static readonly UtilityFamilyRule[] UtilityFamilies =
    [
        new("Revo Uninstaller", ["Revo Uninstaller"]),
        new("CCleaner", ["CCleaner"]),
        new("7-Zip", ["7-Zip"]),
        new("WinRAR", ["WinRAR"]),
        new("Adobe Reader / Acrobat", ["Adobe Acrobat", "Adobe Reader"]),
    ];

    private static readonly MatchRule[] AntivirusRules =
    [
        new("Norton", name => name.Contains("Norton", StringComparison.OrdinalIgnoreCase)),
        new("McAfee", name => name.Contains("McAfee", StringComparison.OrdinalIgnoreCase)),
        new("Avast", name => name.Contains("Avast", StringComparison.OrdinalIgnoreCase)),
        new("AVG", name => AvgWordRegex().IsMatch(name)),
        new("Kaspersky", name => name.Contains("Kaspersky", StringComparison.OrdinalIgnoreCase)),
        new(
            "Bitdefender",
            name => name.Contains("Bitdefender", StringComparison.OrdinalIgnoreCase)
        ),
        new("ESET", name => EsetWordRegex().IsMatch(name)),
        new(
            "Malwarebytes",
            name => name.Contains("Malwarebytes", StringComparison.OrdinalIgnoreCase)
        ),
    ];

    private static readonly string[] NonAntivirusCompanionTokens =
    [
        "Browser",
        "VPN",
        "Cleanup",
        "Driver Updater",
        "Password",
        "BreachGuard",
    ];

    private static readonly MatchRule[] RgbSuiteRules =
    [
        new(
            "Razer Synapse",
            name => name.Contains("Razer Synapse", StringComparison.OrdinalIgnoreCase)
        ),
        new(
            "Armoury Crate",
            name => name.Contains("Armoury Crate", StringComparison.OrdinalIgnoreCase)
        ),
        new("iCUE", name => IcueWordRegex().IsMatch(name)),
        new("MSI Center", name => name.Contains("MSI Center", StringComparison.OrdinalIgnoreCase)),
        new("G HUB", name => GHubWordRegex().IsMatch(name)),
        new("RGB Fusion", name => name.Contains("RGB Fusion", StringComparison.OrdinalIgnoreCase)),
    ];

    private readonly Func<string, (bool Exists, bool IsActive, string? StartupState)>
        _readServiceState;
    private readonly Func<string, string, CancellationToken, Task<(bool Succeeded, string? Error)>>
        _setServiceState;
    private readonly Func<string, (bool Exists, bool IsEnabled)> _readTaskState;
    private readonly Func<string, bool, CancellationToken, Task<(bool Succeeded, string? Error)>>
        _setTaskEnabled;
    private readonly Func<IReadOnlyList<string>> _readInstalledAppNames;

    /// <summary>Default path for the persisted CPU hog radar undo store.</summary>
    public static string DefaultUndoStorePath =>
        Path.Combine(Shared.RevertDirectory, "sud-radar-undo.json");

    /// <summary>
    ///     Initializes a new instance wired to live Windows registry, Service Control Manager,
    ///     Task Scheduler, and uninstall entry providers.
    /// </summary>
    public CpuHogRadarService()
        : this(
            ReadLiveServiceState,
            SetLiveServiceStateAsync,
            ReadLiveTaskState,
            SetLiveTaskEnabledAsync,
            ReadLiveInstalledAppNames
        ) { }

    internal CpuHogRadarService(
        Func<string, (bool Exists, bool IsActive, string? StartupState)> readServiceState,
        Func<string, string, CancellationToken, Task<(bool Succeeded, string? Error)>> setServiceState,
        Func<string, (bool Exists, bool IsEnabled)> readTaskState,
        Func<string, bool, CancellationToken, Task<(bool Succeeded, string? Error)>> setTaskEnabled,
        Func<IReadOnlyList<string>> readInstalledAppNames
    )
    {
        ArgumentNullException.ThrowIfNull(readServiceState);
        ArgumentNullException.ThrowIfNull(setServiceState);
        ArgumentNullException.ThrowIfNull(readTaskState);
        ArgumentNullException.ThrowIfNull(setTaskEnabled);
        ArgumentNullException.ThrowIfNull(readInstalledAppNames);

        _readServiceState = readServiceState;
        _setServiceState = setServiceState;
        _readTaskState = readTaskState;
        _setTaskEnabled = setTaskEnabled;
        _readInstalledAppNames = readInstalledAppNames;
    }

    /// <summary>
    ///     Scans the curated catalog and returns only items that exist on the host or already have
    ///     a saved undo baseline so the user can always revert them.
    /// </summary>
    public IReadOnlyList<CpuHogItem> ScanCpuHogs(string? undoStorePath = null)
    {
        var storePath = ResolveStorePath(undoStorePath);
        var undoEntries = LoadForRead(storePath);
        var results = new List<CpuHogItem>();

        foreach (var definition in KnownHogs)
        {
            var hasUndoBaseline = undoEntries.ContainsKey(definition.Id);
            var (exists, isActive) = definition.Kind switch
            {
                CpuHogTargetKind.WindowsService => ProbeService(definition.TargetName),
                CpuHogTargetKind.ScheduledTask => _readTaskState(definition.TargetName),
                _ => (false, false),
            };

            if (!exists && !hasUndoBaseline)
                continue;

            results.Add(
                new CpuHogItem(
                    definition.Id,
                    definition.DisplayName,
                    definition.Kind,
                    definition.TargetName,
                    definition.Category,
                    definition.Reason,
                    exists && isActive,
                    hasUndoBaseline
                )
            );
        }

        return results;
    }

    /// <summary>
    ///     Detects duplicate utility versions, conflicting third-party antivirus suites, and
    ///     overlapping RGB or peripheral management suites.
    /// </summary>
    public IReadOnlyList<DuplicateAppGroup> DetectDuplicateApps(
        IReadOnlyList<string>? installedAppNames = null
    )
    {
        var source = installedAppNames ?? _readInstalledAppNames();
        var distinctApps = source
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var groups = new List<DuplicateAppGroup>();

        foreach (var family in UtilityFamilies)
        {
            var matches = distinctApps
                .Where(app =>
                    family.MatchTokens.Any(token =>
                        app.Contains(token, StringComparison.OrdinalIgnoreCase)
                    )
                )
                .ToList();

            if (matches.Count >= 2)
            {
                groups.Add(
                    new DuplicateAppGroup(
                        family.FamilyName,
                        matches,
                        $"Foram encontradas {matches.Count} entradas de {family.FamilyName}. Mantenha apenas a versão desejada para evitar conflitos e serviços redundantes."
                    )
                );
            }
        }

        var antivirusCandidates = distinctApps
            .Where(app =>
                !app.Contains("Windows Defender", StringComparison.OrdinalIgnoreCase)
                && !app.Contains("Microsoft Defender", StringComparison.OrdinalIgnoreCase)
                && !IsNonAntivirusCompanionApp(app)
            )
            .ToList();
        AddConflictGroup(
            groups,
            antivirusCandidates,
            AntivirusRules,
            "Antivírus em Conflito",
            "Múltiplos antivírus de terceiros simultâneos causam alto uso de CPU/disco e conflitos de driver. Mantenha apenas uma solução de proteção ativa."
        );

        AddConflictGroup(
            groups,
            distinctApps,
            RgbSuiteRules,
            "Suítes RGB / Periféricos",
            "Múltiplas suítes RGB/periféricos monitoram o hardware em paralelo e disputam acesso aos sensores. Desative os serviços que não utiliza ou consolide os controles."
        );

        return groups;
    }

    /// <summary>
    ///     Disables the specified service or scheduled task and persists its original baseline
    ///     using first-write-wins semantics. Rolls back if persisting the undo entry fails.
    /// </summary>
    public async Task<CpuHogActionResult> DisableCpuHogAsync(
        CpuHogItem item,
        string? undoStorePath = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();

        var storePath = ResolveStorePath(undoStorePath);

        return item.Kind switch
        {
            CpuHogTargetKind.WindowsService => await DisableServiceAsync(
                item,
                storePath,
                cancellationToken
            ),
            CpuHogTargetKind.ScheduledTask => await DisableTaskAsync(
                item,
                storePath,
                cancellationToken
            ),
            _ => new CpuHogActionResult(false, $"Tipo de alvo não suportado: {item.Kind}."),
        };
    }

    /// <summary>
    ///     Restores a previously disabled service or scheduled task from the undo store and removes
    ///     the stored entry only after the restore succeeds.
    /// </summary>
    public async Task<CpuHogActionResult> RevertCpuHogAsync(
        string itemId,
        string? undoStorePath = null,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrWhiteSpace(itemId))
            return new CpuHogActionResult(false, "Identificador do item inválido.");

        cancellationToken.ThrowIfCancellationRequested();
        var storePath = ResolveStorePath(undoStorePath);

        Dictionary<string, CpuHogUndoEntry> entries;
        try
        {
            entries = LoadStrict(storePath);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new CpuHogActionResult(
                false,
                $"Não foi possível ler o arquivo de reversão: {ex.Message}"
            );
        }

        if (!entries.TryGetValue(itemId, out var entry) || entry is null)
        {
            return new CpuHogActionResult(
                false,
                $"Nenhum ponto de reversão salvo para '{itemId}'."
            );
        }

        var restoreResult = await RestoreEntryAsync(entry, cancellationToken);
        if (!restoreResult.Succeeded)
            return restoreResult;

        try
        {
            RemoveUndoEntry(storePath, itemId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new CpuHogActionResult(
                false,
                $"O item foi restaurado, mas não foi possível remover a entrada de reversão: {ex.Message}"
            );
        }

        return new CpuHogActionResult(true, null);
    }

    private (bool Exists, bool IsActive) ProbeService(string serviceName)
    {
        var (exists, isActive, _) = _readServiceState(serviceName);
        return (exists, isActive);
    }

    private async Task<CpuHogActionResult> DisableServiceAsync(
        CpuHogItem item,
        string storePath,
        CancellationToken cancellationToken
    )
    {
        var (exists, isActive, startupState) = _readServiceState(item.TargetName);
        if (!exists)
        {
            return new CpuHogActionResult(
                false,
                $"O serviço '{item.TargetName}' não foi encontrado neste computador."
            );
        }

        if (string.IsNullOrWhiteSpace(startupState))
        {
            return new CpuHogActionResult(
                false,
                $"Não foi possível ler o modo de inicialização do serviço '{item.TargetName}'."
            );
        }

        if (
            !isActive
            || string.Equals(
                startupState,
                nameof(ServiceStartupType.Disabled),
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            return new CpuHogActionResult(true, null);
        }

        var (succeeded, error) = await _setServiceState(
            item.TargetName,
            nameof(ServiceStartupType.Disabled),
            cancellationToken
        );
        if (!succeeded)
        {
            return new CpuHogActionResult(
                false,
                error ?? $"Falha ao desativar o serviço '{item.TargetName}'."
            );
        }

        var baseline = new CpuHogUndoEntry(
            item.Id,
            CpuHogTargetKind.WindowsService,
            item.TargetName,
            startupState
        );

        try
        {
            PersistBaselineFirstWriteWins(storePath, baseline);
            return new CpuHogActionResult(true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var rollbackDetail = await TryRollbackServiceAsync(item.TargetName, startupState);
            return new CpuHogActionResult(
                false,
                $"Falha ao salvar o backup de reversão: {ex.Message}.{rollbackDetail}"
            );
        }
    }

    private async Task<CpuHogActionResult> DisableTaskAsync(
        CpuHogItem item,
        string storePath,
        CancellationToken cancellationToken
    )
    {
        var (exists, isEnabled) = _readTaskState(item.TargetName);
        if (!exists)
        {
            return new CpuHogActionResult(
                false,
                $"A tarefa agendada '{item.TargetName}' não foi encontrada neste computador."
            );
        }

        if (!isEnabled)
            return new CpuHogActionResult(true, null);

        var (succeeded, error) = await _setTaskEnabled(item.TargetName, false, cancellationToken);
        if (!succeeded)
        {
            return new CpuHogActionResult(
                false,
                error ?? $"Falha ao desativar a tarefa agendada '{item.TargetName}'."
            );
        }

        var baseline = new CpuHogUndoEntry(
            item.Id,
            CpuHogTargetKind.ScheduledTask,
            item.TargetName,
            isEnabled ? bool.TrueString : bool.FalseString
        );

        try
        {
            PersistBaselineFirstWriteWins(storePath, baseline);
            return new CpuHogActionResult(true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var rollbackDetail = await TryRollbackTaskAsync(item.TargetName, isEnabled);
            return new CpuHogActionResult(
                false,
                $"Falha ao salvar o backup de reversão: {ex.Message}.{rollbackDetail}"
            );
        }
    }

    private async Task<CpuHogActionResult> RestoreEntryAsync(
        CpuHogUndoEntry entry,
        CancellationToken cancellationToken
    )
    {
        switch (entry.Kind)
        {
            case CpuHogTargetKind.WindowsService:
            {
                var (succeeded, error) = await _setServiceState(
                    entry.TargetName,
                    entry.PreviousState,
                    cancellationToken
                );
                return succeeded
                    ? new CpuHogActionResult(true, null)
                    : new CpuHogActionResult(
                        false,
                        error ?? $"Falha ao restaurar o serviço '{entry.TargetName}'."
                    );
            }
            case CpuHogTargetKind.ScheduledTask:
            {
                if (!bool.TryParse(entry.PreviousState, out var previousEnabled))
                {
                    return new CpuHogActionResult(
                        false,
                        $"Estado anterior inválido para a tarefa '{entry.TargetName}': '{entry.PreviousState}'."
                    );
                }

                var (succeeded, error) = await _setTaskEnabled(
                    entry.TargetName,
                    previousEnabled,
                    cancellationToken
                );
                return succeeded
                    ? new CpuHogActionResult(true, null)
                    : new CpuHogActionResult(
                        false,
                        error ?? $"Falha ao restaurar a tarefa agendada '{entry.TargetName}'."
                    );
            }
            default:
                return new CpuHogActionResult(
                    false,
                    $"Tipo de alvo não suportado: {entry.Kind}."
                );
        }
    }

    private async Task<string> TryRollbackServiceAsync(string targetName, string previousStartup)
    {
        if (
            string.Equals(
                previousStartup,
                nameof(ServiceStartupType.Disabled),
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            return string.Empty;
        }

        try
        {
            var (succeeded, error) = await _setServiceState(
                targetName,
                previousStartup,
                CancellationToken.None
            );
            return succeeded
                ? $" O serviço '{targetName}' foi revertido para '{previousStartup}'."
                : $" Não foi possível reverter o serviço '{targetName}': {error}";
        }
        catch (Exception ex)
        {
            return $" Não foi possível reverter o serviço '{targetName}': {ex.Message}";
        }
    }

    private async Task<string> TryRollbackTaskAsync(string targetName, bool previousEnabled)
    {
        if (!previousEnabled)
            return string.Empty;

        try
        {
            var (succeeded, error) = await _setTaskEnabled(
                targetName,
                true,
                CancellationToken.None
            );
            return succeeded
                ? $" A tarefa '{targetName}' foi reativada."
                : $" Não foi possível reativar a tarefa '{targetName}': {error}";
        }
        catch (Exception ex)
        {
            return $" Não foi possível reativar a tarefa '{targetName}': {ex.Message}";
        }
    }

    private static bool IsNonAntivirusCompanionApp(string appName) =>
        NonAntivirusCompanionTokens.Any(token =>
            appName.Contains(token, StringComparison.OrdinalIgnoreCase)
        );

    private static void AddConflictGroup(
        List<DuplicateAppGroup> groups,
        IReadOnlyList<string> installedApps,
        IReadOnlyList<MatchRule> rules,
        string familyName,
        string recommendation
    )
    {
        var matchedVendors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matchedApps = new List<string>();

        foreach (var app in installedApps)
        {
            var appMatched = false;
            foreach (var rule in rules)
            {
                if (!rule.Predicate(app))
                    continue;

                matchedVendors.Add(rule.Name);
                appMatched = true;
            }

            if (appMatched)
                matchedApps.Add(app);
        }

        if (matchedVendors.Count >= 2)
        {
            groups.Add(new DuplicateAppGroup(familyName, matchedApps, recommendation));
        }
    }

    private static string ResolveStorePath(string? undoStorePath) =>
        string.IsNullOrWhiteSpace(undoStorePath) ? DefaultUndoStorePath : undoStorePath;

    private static void PersistBaselineFirstWriteWins(string storePath, CpuHogUndoEntry candidate)
    {
        lock (_storeLock)
        {
            var entries = LoadForMutationUnsafe(storePath);
            if (entries.ContainsKey(candidate.ItemId))
                return;

            entries[candidate.ItemId] = candidate;
            WriteUnsafe(storePath, entries);
        }
    }

    private static void RemoveUndoEntry(string storePath, string itemId)
    {
        lock (_storeLock)
        {
            if (!File.Exists(storePath))
                return;

            var entries = LoadForMutationUnsafe(storePath);
            if (entries.Remove(itemId))
                WriteUnsafe(storePath, entries);
        }
    }

    private static Dictionary<string, CpuHogUndoEntry> LoadForRead(string storePath)
    {
        lock (_storeLock)
        {
            try
            {
                return LoadNoBackupUnsafe(storePath, allowCorruptAsEmpty: true);
            }
            catch
            {
                return CreateEmptyStore();
            }
        }
    }

    private static Dictionary<string, CpuHogUndoEntry> LoadStrict(string storePath)
    {
        lock (_storeLock)
        {
            return LoadNoBackupUnsafe(storePath, allowCorruptAsEmpty: false);
        }
    }

    private static Dictionary<string, CpuHogUndoEntry> LoadNoBackupUnsafe(
        string storePath,
        bool allowCorruptAsEmpty
    )
    {
        if (!File.Exists(storePath))
            return CreateEmptyStore();

        var json = File.ReadAllText(storePath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(json))
            return CreateEmptyStore();

        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, CpuHogUndoEntry?>>(
                json,
                _jsonOptions
            );
            if (parsed is null)
                return CreateEmptyStore();

            var result = CreateEmptyStore();
            foreach (var (key, value) in parsed)
            {
                if (value is null)
                {
                    if (!allowCorruptAsEmpty)
                        throw new JsonException(
                            $"O arquivo de reversão contém entrada nula para '{key}'."
                        );

                    continue;
                }

                result[key] = value;
            }

            return result;
        }
        catch (JsonException) when (allowCorruptAsEmpty)
        {
            return CreateEmptyStore();
        }
    }

    private static Dictionary<string, CpuHogUndoEntry> LoadForMutationUnsafe(string storePath)
    {
        if (!File.Exists(storePath))
            return CreateEmptyStore();

        var json = File.ReadAllText(storePath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(json))
            return CreateEmptyStore();

        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, CpuHogUndoEntry?>>(
                json,
                _jsonOptions
            );
            if (parsed is not null)
            {
                var result = CreateEmptyStore();
                foreach (var (key, value) in parsed)
                {
                    if (value is null)
                        throw new JsonException(
                            $"O arquivo de reversão contém entrada nula para '{key}'."
                        );

                    result[key] = value;
                }

                return result;
            }
        }
        catch (JsonException)
        {
            // Preserve the corrupt file before starting a fresh store below.
        }

        PreserveCorruptStoreBackupUnsafe(storePath);
        return CreateEmptyStore();
    }

    private static Dictionary<string, CpuHogUndoEntry> CreateEmptyStore() =>
        new(StringComparer.OrdinalIgnoreCase);

    private static void PreserveCorruptStoreBackupUnsafe(string storePath)
    {
        var fullPath = Path.GetFullPath(storePath);
        var backupPath = $"{fullPath}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}.bak";
        if (File.Exists(backupPath))
        {
            backupPath =
                $"{fullPath}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.bak";
        }

        File.Copy(fullPath, backupPath, overwrite: false);
    }

    private static void WriteUnsafe(string storePath, Dictionary<string, CpuHogUndoEntry> entries)
    {
        var fullPath = Path.GetFullPath(storePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var json = JsonSerializer.Serialize(entries, _jsonOptions);
            File.WriteAllText(
                tempPath,
                json,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
            );
            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }

    private static (bool Exists, bool IsActive, string? StartupState) ReadLiveServiceState(
        string serviceName
    )
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"{ServicesRegistryRoot}\{serviceName}"
            );
            if (key is null)
                return (false, false, null);

            if (key.GetValue("Start") is not int startValue)
                return (false, false, null);

            var delayedAutoStart = key.GetValue("DelayedAutostart") is int delayed && delayed == 1;
            var startupState = startValue switch
            {
                2 when delayedAutoStart => nameof(ServiceStartupType.AutomaticDelayedStart),
                2 => nameof(ServiceStartupType.Automatic),
                3 => nameof(ServiceStartupType.Manual),
                4 => nameof(ServiceStartupType.Disabled),
                _ => null,
            };

            if (startupState is null)
                return (false, false, null);

            return (true, startValue != 4, startupState);
        }
        catch
        {
            return (false, false, null);
        }
    }

    private static async Task<(bool Succeeded, string? Error)> SetLiveServiceStateAsync(
        string serviceName,
        string startupState,
        CancellationToken cancellationToken
    )
    {
        var scStartMode = MapToScStartMode(startupState);
        if (scStartMode is null)
            return (false, $"Modo de inicialização inválido: '{startupState}'.");

        var (configExitCode, configOutput) = await RunScAsync(
            ["config", serviceName, "start=", scStartMode],
            cancellationToken
        );
        if (configExitCode != 0)
        {
            var error = string.IsNullOrWhiteSpace(configOutput)
                ? $"sc.exe config falhou com código {configExitCode}."
                : configOutput.Trim();
            return (false, error);
        }

        if (string.Equals(scStartMode, "disabled", StringComparison.Ordinal))
        {
            // Stop is best-effort once startup mode is already Disabled so undo remains tracked.
            try
            {
                using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                _ = await RunScAsync(["stop", serviceName], stopCts.Token);
            }
            catch
            {
                // Keep returning success so the startup mode change is persisted for undo.
            }
        }

        return (true, null);
    }

    private static string? MapToScStartMode(string startupState) =>
        startupState.Trim().ToLowerInvariant() switch
        {
            "automatic" or "auto" => "auto",
            "automaticdelayedstart" or "delayedauto" or "delayed-auto" => "delayed-auto",
            "manual" or "demand" => "demand",
            "disabled" => "disabled",
            _ => null,
        };

    private static async Task<(int ExitCode, string Output)> RunScAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken
    )
    {
        var scPath = Path.Combine(Environment.SystemDirectory, "sc.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = scPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var arg in arguments)
            startInfo.ArgumentList.Add(arg);

        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }

        if (process is null)
            return (-1, "Não foi possível iniciar o processo sc.exe.");

        using (process)
        {
            Task<string>? stdoutTask = null;
            Task<string>? stderrTask = null;
            try
            {
                stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
                await process.WaitForExitAsync(cancellationToken);

                var stdout = await stdoutTask;
                var stderr = await stderrTask;
                var combined = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}";
                return (process.ExitCode, combined);
            }
            catch (OperationCanceledException)
            {
                TryKillProcess(process);
                await ObserveStreamTasksAsync(stdoutTask, stderrTask);
                throw;
            }
            catch (Exception ex)
            {
                TryKillProcess(process);
                await ObserveStreamTasksAsync(stdoutTask, stderrTask);
                return (-1, ex.Message);
            }
        }
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Best-effort process cleanup.
        }
    }

    private static async Task ObserveStreamTasksAsync(Task? stdoutTask, Task? stderrTask)
    {
        if (stdoutTask is not null)
            await stdoutTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        if (stderrTask is not null)
            await stderrTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private static (bool Exists, bool IsEnabled) ReadLiveTaskState(string targetName)
    {
        try
        {
            using var ts = new TaskService();
            using var task = FindTask(ts, targetName);
            return task is null ? (false, false) : (true, task.Enabled);
        }
        catch
        {
            return (false, false);
        }
    }

    private static Task<(bool Succeeded, string? Error)> SetLiveTaskEnabledAsync(
        string targetName,
        bool enabled,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var ts = new TaskService();
            using var task = FindTask(ts, targetName);
            if (task is null)
            {
                return Task.FromResult<(bool, string?)>(
                    (false, $"Tarefa agendada '{targetName}' não encontrada.")
                );
            }

            task.Enabled = enabled;
            return Task.FromResult<(bool, string?)>((true, null));
        }
        catch (UnauthorizedAccessException ex)
        {
            return Task.FromResult<(bool, string?)>((false, ex.Message));
        }
        catch (Exception ex)
        {
            return Task.FromResult<(bool, string?)>((false, ex.Message));
        }
    }

    private static ScheduledTask? FindTask(TaskService ts, string targetName)
    {
        try
        {
            var direct = ts.GetTask(targetName);
            if (direct is not null)
                return direct;
        }
        catch
        {
            // Fall through to recursive lookup by task name.
        }

        ScheduledTask? bestExact = null;
        ScheduledTask? bestPrefix = null;
        try
        {
            using var rootFolder = ts.RootFolder;
            CollectBestTaskMatch(rootFolder, targetName, ref bestExact, ref bestPrefix);
            if (bestExact is not null)
            {
                bestPrefix?.Dispose();
                bestPrefix = null;
                return bestExact;
            }

            return bestPrefix;
        }
        catch
        {
            bestExact?.Dispose();
            bestPrefix?.Dispose();
            throw;
        }
    }

    private static void CollectBestTaskMatch(
        TaskFolder folder,
        string targetName,
        ref ScheduledTask? bestExact,
        ref ScheduledTask? bestPrefix
    )
    {
        try
        {
            using var tasks = folder.Tasks;
            foreach (var task in tasks)
            {
                var keep = false;
                try
                {
                    var isExact =
                        string.Equals(task.Name, targetName, StringComparison.OrdinalIgnoreCase)
                        || task.Path.EndsWith($"\\{targetName}", StringComparison.OrdinalIgnoreCase);

                    if (isExact)
                    {
                        if (
                            bestExact is null
                            || string.Compare(
                                task.Path,
                                bestExact.Path,
                                StringComparison.OrdinalIgnoreCase
                            ) < 0
                        )
                        {
                            bestExact?.Dispose();
                            bestExact = task;
                            keep = true;
                        }
                    }
                    else if (
                        bestExact is null
                        && task.Name.StartsWith(
                            $"{targetName} ",
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        if (
                            bestPrefix is null
                            || string.Compare(
                                task.Path,
                                bestPrefix.Path,
                                StringComparison.OrdinalIgnoreCase
                            ) < 0
                        )
                        {
                            bestPrefix?.Dispose();
                            bestPrefix = task;
                            keep = true;
                        }
                    }
                }
                catch
                {
                    // Ignore tasks whose metadata cannot be read.
                }
                finally
                {
                    if (!keep)
                        task.Dispose();
                }
            }
        }
        catch
        {
            // Ignore folders whose tasks cannot be enumerated.
        }

        try
        {
            using var subFolders = folder.SubFolders;
            foreach (var subFolder in subFolders)
            {
                using (subFolder)
                {
                    CollectBestTaskMatch(subFolder, targetName, ref bestExact, ref bestPrefix);
                }
            }
        }
        catch
        {
            // Ignore inaccessible subfolders.
        }
    }

    private static IReadOnlyList<string> ReadLiveInstalledAppNames()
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
                        if (childKey is null)
                            continue;

                        if (childKey.GetValue("SystemComponent") is int systemComponent && systemComponent == 1)
                            continue;

                        if (
                            childKey.GetValue("ReleaseType") is string releaseType
                            && !string.IsNullOrWhiteSpace(releaseType)
                        )
                        {
                            continue;
                        }

                        if (
                            childKey.GetValue("ParentKeyName") is string parentKeyName
                            && !string.IsNullOrWhiteSpace(parentKeyName)
                        )
                        {
                            continue;
                        }

                        if (
                            childKey.GetValue("DisplayName") is string displayName
                            && !string.IsNullOrWhiteSpace(displayName)
                        )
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

        return names;
    }

    [GeneratedRegex(@"\bAVG\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AvgWordRegex();

    [GeneratedRegex(@"\bESET\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EsetWordRegex();

    [GeneratedRegex(@"\biCUE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IcueWordRegex();

    [GeneratedRegex(@"\bG HUB\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GHubWordRegex();

    private sealed record CpuHogDefinition(
        string Id,
        string DisplayName,
        CpuHogTargetKind Kind,
        string TargetName,
        string Category,
        string Reason
    );

    private sealed record UtilityFamilyRule(string FamilyName, string[] MatchTokens);

    private sealed record MatchRule(string Name, Func<string, bool> Predicate);
}
