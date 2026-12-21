using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using optimizerDuck.Common.Helpers;
using optimizerDuck.Services.System;
using optimizerDuck.SudModules.Maintenance.Models;

namespace optimizerDuck.SudModules.Maintenance.Services;

/// <summary>
///     Applies and reverts official Microsoft Windows Update deferral policies ("Só Segurança")
///     with strict Windows Edition gating and first-write-wins atomic undo persistence.
/// </summary>
public sealed class WindowsUpdatePolicyService
{
    /// <summary>Default Registry subkey for official Windows Update policies.</summary>
    public const string DefaultPolicyBaseSubKey = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";

    private const string AuRelativeSubKey = "AU";
    private const int DeferFeatureUpdatesEnabled = 1;
    private const int DeferFeatureUpdatesDaysTarget = 365;
    private const int DeferQualityUpdatesEnabled = 1;
    private const int DeferQualityUpdatesDaysTarget = 4;
    private const int NoAutoRebootEnabled = 1;

    private const string HomeUnsupportedMessage =
        "Windows Home ignora as políticas de adiamento do Windows Update (GPO/CSP). O SUD Optimizer recusa aplicar alterações placebo nesta edição.";

    private const string UnknownUnsupportedMessage =
        "Não foi possível confirmar a edição do Windows; a política só é aplicada em Windows Pro, Enterprise, Education ou Server.";

    private const string SupportedEditionMessage =
        "Edição compatível com políticas oficiais de adiamento do Windows Update.";

    private static readonly PolicyTarget[] Targets =
    [
        new("", "DeferFeatureUpdates", DeferFeatureUpdatesEnabled),
        new("", "DeferFeatureUpdatesPeriodInDays", DeferFeatureUpdatesDaysTarget),
        new("", "DeferQualityUpdates", DeferQualityUpdatesEnabled),
        new("", "DeferQualityUpdatesPeriodInDays", DeferQualityUpdatesDaysTarget),
        new(AuRelativeSubKey, "NoAutoRebootWithLoggedOnUsers", NoAutoRebootEnabled),
    ];

    private static readonly HashSet<(string RelativeSubKey, string ValueName)> AllowedTargetKeys =
        Targets
            .Select(static t => (t.RelativeSubKey, t.ValueName))
            .ToHashSet(TargetKeyComparer.Instance);

    private static readonly Lock _lock = new();
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    private readonly Func<WindowsEdition> _getWindowsEdition;
    private readonly Func<string> _getEditionDisplay;
    private readonly RegistryHive _registryHive;
    private readonly string _policyBaseSubKey;
    private readonly ILogger<WindowsUpdatePolicyService> _logger;

    /// <summary>Default path for the persisted Windows Update policy undo baseline.</summary>
    public static string DefaultUndoStorePath =>
        Path.Combine(Shared.RevertDirectory, "sud-wu-policy-undo.json");

    /// <summary>Initializes a new instance wired to live Windows edition info and HKLM policies.</summary>
    public WindowsUpdatePolicyService(
        SystemInfoService systemInfoService,
        ILogger<WindowsUpdatePolicyService> logger
    )
        : this(
            () => Require(systemInfoService, nameof(systemInfoService)).Snapshot.Windows.Edition,
            () =>
                FormatEditionDisplay(
                    Require(systemInfoService, nameof(systemInfoService)).Snapshot.Windows
                ),
            RegistryHive.LocalMachine,
            DefaultPolicyBaseSubKey,
            Require(logger, nameof(logger))
        ) { }

    internal WindowsUpdatePolicyService(
        Func<WindowsEdition> getWindowsEdition,
        Func<string> getEditionDisplay,
        RegistryHive registryHive,
        string policyBaseSubKey,
        ILogger<WindowsUpdatePolicyService> logger
    )
    {
        ArgumentNullException.ThrowIfNull(getWindowsEdition);
        ArgumentNullException.ThrowIfNull(getEditionDisplay);
        ArgumentException.ThrowIfNullOrWhiteSpace(policyBaseSubKey);
        ArgumentNullException.ThrowIfNull(logger);

        _getWindowsEdition = getWindowsEdition;
        _getEditionDisplay = getEditionDisplay;
        _registryHive = registryHive;
        _policyBaseSubKey = policyBaseSubKey;
        _logger = logger;
    }

    /// <summary>
    ///     Reads Windows Edition eligibility, current Registry policy values (read-only), and undo
    ///     baseline availability without throwing on corrupt or unreadable undo files.
    /// </summary>
    public WindowsUpdatePolicyStatus GetStatus(string? undoStorePath = null)
    {
        var storePath = ResolveStorePath(undoStorePath);
        var edition = _getWindowsEdition();
        var editionDisplay = _getEditionDisplay();
        var (isSupported, supportMessage) = EvaluateEditionSupport(edition);

        var probes = ReadAllTargetsReadOnly();
        var existingCount = 0;
        var exactMatchCount = 0;
        int? deferFeatureDays = null;
        int? deferQualityDays = null;
        bool? noAutoReboot = null;

        foreach (var (target, probe) in probes)
        {
            if (probe.Error is not null || !probe.Existed)
                continue;

            existingCount++;
            if (probe.Kind == RegistryValueKind.DWord && probe.Value is int dwordValue)
            {
                if (dwordValue == target.TargetValue)
                    exactMatchCount++;

                if (
                    string.Equals(target.RelativeSubKey, "", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(
                        target.ValueName,
                        "DeferFeatureUpdatesPeriodInDays",
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    deferFeatureDays = dwordValue;
                }
                else if (
                    string.Equals(target.RelativeSubKey, "", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(
                        target.ValueName,
                        "DeferQualityUpdatesPeriodInDays",
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    deferQualityDays = dwordValue;
                }
                else if (
                    string.Equals(
                        target.RelativeSubKey,
                        AuRelativeSubKey,
                        StringComparison.OrdinalIgnoreCase
                    )
                    && string.Equals(
                        target.ValueName,
                        "NoAutoRebootWithLoggedOnUsers",
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    noAutoReboot = dwordValue switch
                    {
                        0 => false,
                        1 => true,
                        _ => null,
                    };
                }
            }
        }

        var state =
            exactMatchCount == Targets.Length ? WindowsUpdatePolicyState.Active
            : existingCount > 0 ? WindowsUpdatePolicyState.Partial
            : WindowsUpdatePolicyState.Off;

        var hasUndoBaseline = ReadUndoState(storePath).Kind == UndoReadKind.Valid;

        return new WindowsUpdatePolicyStatus(
            Edition: edition,
            EditionDisplay: editionDisplay,
            IsEditionSupported: isSupported,
            EditionSupportMessage: supportMessage,
            State: state,
            HasUndoBaseline: hasUndoBaseline,
            DeferFeatureUpdatesDays: deferFeatureDays,
            DeferQualityUpdatesDays: deferQualityDays,
            NoAutoRebootWithLoggedOnUsers: noAutoReboot
        );
    }

    /// <summary>
    ///     Validates Windows Edition support, persists a first-write-wins Registry backup
    ///     atomically, and writes all 5 official Windows Update deferral DWORD values.
    /// </summary>
    public MaintenanceActionResult ApplySecurityOnlyPolicy(string? undoStorePath = null)
    {
        lock (_lock)
        {
            var edition = _getWindowsEdition();
            var (isSupported, supportMessage) = EvaluateEditionSupport(edition);
            if (!isSupported)
                return new MaintenanceActionResult(false, supportMessage);

            var storePath = ResolveStorePath(undoStorePath);
            var existingRead = ReadUndoStateUnsafe(storePath);
            if (existingRead.Kind == UndoReadKind.Unreadable)
            {
                return new MaintenanceActionResult(
                    false,
                    $"Não foi possível ler o arquivo de backup das políticas do Windows Update: {existingRead.Error}"
                );
            }

            var createdFreshBaseline = false;
            if (existingRead.Kind is UndoReadKind.Missing or UndoReadKind.Corrupt)
            {
                if (!TryCaptureBaseline(out var candidate, out var captureError))
                {
                    return new MaintenanceActionResult(
                        false,
                        $"Não foi possível ler os valores atuais do Registro antes de aplicar a política: {captureError}"
                    );
                }

                try
                {
                    if (existingRead.Kind == UndoReadKind.Corrupt)
                        PreserveCorruptStoreBackupUnsafe(storePath);

                    WriteUndoUnsafe(storePath, candidate!);
                    createdFreshBaseline = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return new MaintenanceActionResult(
                        false,
                        $"Falha ao salvar o backup das políticas do Windows Update: {ex.Message}"
                    );
                }
            }

            var writesSucceeded = 0;
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(_registryHive, RegistryView.Registry64);
                foreach (var target in Targets)
                {
                    var fullPath = FullSubKeyPath(target.RelativeSubKey);
                    using var subKey = baseKey.CreateSubKey(fullPath, writable: true);
                    if (subKey is null)
                    {
                        throw new IOException(
                            $"Não foi possível criar ou abrir a chave '{fullPath}'."
                        );
                    }

                    subKey.SetValue(target.ValueName, target.TargetValue, RegistryValueKind.DWord);
                    writesSucceeded++;
                }
            }
            catch (Exception ex)
                when (ex is UnauthorizedAccessException or SecurityException or IOException)
            {
                if (createdFreshBaseline && writesSucceeded == 0)
                    TryDeleteUndoFileUnsafe(storePath);

                _logger.LogWarning(
                    ex,
                    "Failed applying Windows Update security-only policy after {WritesSucceeded} writes",
                    writesSucceeded
                );

                return new MaintenanceActionResult(
                    false,
                    $"Não foi possível aplicar as políticas do Windows Update: {ex.Message}"
                );
            }

            return new MaintenanceActionResult(
                true,
                "Políticas do Windows Update (Só Segurança) aplicadas com sucesso.",
                RequiresRestart: false
            );
        }
    }

    /// <summary>
    ///     Replays the persisted Registry backup, verifies every target matches the backup, and
    ///     removes the undo file only after full verified restoration.
    /// </summary>
    public MaintenanceActionResult RevertPolicy(string? undoStorePath = null)
    {
        lock (_lock)
        {
            var storePath = ResolveStorePath(undoStorePath);
            var readResult = ReadUndoStateUnsafe(storePath);
            switch (readResult.Kind)
            {
                case UndoReadKind.Missing:
                    return new MaintenanceActionResult(
                        false,
                        "Não existe backup das políticas do Windows Update para reverter."
                    );
                case UndoReadKind.Corrupt:
                    return new MaintenanceActionResult(
                        false,
                        $"O arquivo de backup das políticas do Windows Update está corrompido e não foi removido: {readResult.Error}"
                    );
                case UndoReadKind.Unreadable:
                    return new MaintenanceActionResult(
                        false,
                        $"Não foi possível ler o arquivo de backup das políticas do Windows Update: {readResult.Error}"
                    );
            }

            var undo = readResult.State!;
            var errors = new List<string>();

            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(_registryHive, RegistryView.Registry64);

                foreach (var backup in undo.Backups)
                {
                    try
                    {
                        RestoreSingleBackup(baseKey, backup);
                    }
                    catch (Exception ex)
                        when (ex
                                is UnauthorizedAccessException
                                    or SecurityException
                                    or IOException
                                    or FormatException
                        )
                    {
                        errors.Add($"{DescribeTarget(backup)}: {ex.Message}");
                    }
                }

                foreach (var backup in undo.Backups)
                {
                    if (!VerifySingleBackup(baseKey, backup, out var verifyError))
                        errors.Add($"{DescribeTarget(backup)}: {verifyError}");
                }
            }
            catch (Exception ex)
                when (ex is UnauthorizedAccessException or SecurityException or IOException)
            {
                errors.Add(ex.Message);
            }

            if (errors.Count > 0)
            {
                _logger.LogWarning(
                    "Windows Update policy revert failed verification; keeping undo file intact. Errors: {Errors}",
                    string.Join(" | ", errors)
                );

                return new MaintenanceActionResult(
                    false,
                    $"Não foi possível restaurar totalmente as políticas do Windows Update (backup mantido): {string.Join("; ", errors)}"
                );
            }

            try
            {
                if (File.Exists(storePath))
                    File.Delete(storePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new MaintenanceActionResult(
                    false,
                    $"Políticas restauradas, mas não foi possível remover o arquivo de backup: {ex.Message}"
                );
            }

            return new MaintenanceActionResult(
                true,
                "Políticas do Windows Update restauradas para o estado anterior com sucesso.",
                RequiresRestart: false
            );
        }
    }

    private static (bool IsSupported, string Message) EvaluateEditionSupport(
        WindowsEdition edition
    ) =>
        edition switch
        {
            WindowsEdition.Pro
            or WindowsEdition.Enterprise
            or WindowsEdition.Education
            or WindowsEdition.Server => (true, SupportedEditionMessage),
            WindowsEdition.Home => (false, HomeUnsupportedMessage),
            _ => (false, UnknownUnsupportedMessage),
        };

    private static string FormatEditionDisplay(WindowsInfo windows)
    {
        var label = windows.Edition switch
        {
            WindowsEdition.Home => "Windows Home",
            WindowsEdition.Pro => "Windows Pro",
            WindowsEdition.Enterprise => "Windows Enterprise",
            WindowsEdition.Education => "Windows Education",
            WindowsEdition.Server => "Windows Server",
            _ => "Desconhecida",
        };

        return string.IsNullOrWhiteSpace(windows.EditionId)
            ? label
            : $"{label} ({windows.EditionId})";
    }

    private IReadOnlyList<(PolicyTarget Target, RegistryProbeResult Probe)> ReadAllTargetsReadOnly()
    {
        var results = new List<(PolicyTarget, RegistryProbeResult)>(Targets.Length);
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(_registryHive, RegistryView.Registry64);
            foreach (var target in Targets)
            {
                results.Add(
                    (target, ReadSingleValue(baseKey, target.RelativeSubKey, target.ValueName))
                );
            }
        }
        catch (Exception ex)
            when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            _logger.LogWarning(ex, "Could not open Registry hive to inspect Windows Update policy");
            foreach (var target in Targets)
                results.Add((target, new RegistryProbeResult(false, RegistryValueKind.None, null, ex.Message)));
        }

        return results;
    }

    private bool TryCaptureBaseline(
        out WindowsUpdatePolicyUndoState? state,
        out string? error
    )
    {
        state = null;
        error = null;

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(_registryHive, RegistryView.Registry64);
            var backups = new List<RegistryValueBackup>(Targets.Length);

            foreach (var target in Targets)
            {
                var probe = ReadSingleValue(baseKey, target.RelativeSubKey, target.ValueName);
                if (probe.Error is not null)
                {
                    error = $"{target.ValueName}: {probe.Error}";
                    return false;
                }

                if (!probe.Existed)
                {
                    backups.Add(
                        new RegistryValueBackup(
                            RelativeSubKey: target.RelativeSubKey,
                            ValueName: target.ValueName,
                            Existed: false,
                            ValueKind: null,
                            SerializedValue: null
                        )
                    );
                    continue;
                }

                if (
                    !TrySerializeValue(
                        probe.Kind,
                        probe.Value!,
                        out var serialized,
                        out var serializeError
                    )
                )
                {
                    error = $"{target.ValueName}: {serializeError}";
                    return false;
                }

                backups.Add(
                    new RegistryValueBackup(
                        RelativeSubKey: target.RelativeSubKey,
                        ValueName: target.ValueName,
                        Existed: true,
                        ValueKind: probe.Kind.ToString(),
                        SerializedValue: serialized
                    )
                );
            }

            state = new WindowsUpdatePolicyUndoState(DateTimeOffset.UtcNow, backups);
            return true;
        }
        catch (Exception ex)
            when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            error = ex.Message;
            return false;
        }
    }

    private RegistryProbeResult ReadSingleValue(
        RegistryKey baseKey,
        string relativeSubKey,
        string valueName
    )
    {
        try
        {
            var fullPath = FullSubKeyPath(relativeSubKey);
            using var subKey = baseKey.OpenSubKey(fullPath, writable: false);
            if (subKey is null)
                return new RegistryProbeResult(false, RegistryValueKind.None, null, null);

            var value = subKey.GetValue(
                valueName,
                null,
                RegistryValueOptions.DoNotExpandEnvironmentNames
            );
            if (value is null)
                return new RegistryProbeResult(false, RegistryValueKind.None, null, null);

            var kind = subKey.GetValueKind(valueName);
            return new RegistryProbeResult(true, kind, value, null);
        }
        catch (Exception ex)
            when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            _logger.LogWarning(
                ex,
                "Could not read Registry value {SubKey}\\{ValueName}",
                relativeSubKey,
                valueName
            );
            return new RegistryProbeResult(false, RegistryValueKind.None, null, ex.Message);
        }
    }

    private void RestoreSingleBackup(RegistryKey baseKey, RegistryValueBackup backup)
    {
        var fullPath = FullSubKeyPath(backup.RelativeSubKey);
        if (!backup.Existed)
        {
            using var subKey = baseKey.OpenSubKey(fullPath, writable: true);
            subKey?.DeleteValue(backup.ValueName, throwOnMissingValue: false);
            return;
        }

        if (
            !TryDeserializeValue(
                backup.ValueKind,
                backup.SerializedValue,
                out var kind,
                out var value,
                out var error
            )
        )
        {
            throw new FormatException(error ?? "Valor de backup inválido.");
        }

        using var writableKey = baseKey.CreateSubKey(fullPath, writable: true);
        if (writableKey is null)
            throw new IOException($"Não foi possível criar ou abrir a chave '{fullPath}'.");

        writableKey.SetValue(backup.ValueName, value!, kind);
    }

    private bool VerifySingleBackup(
        RegistryKey baseKey,
        RegistryValueBackup backup,
        out string? error
    )
    {
        var probe = ReadSingleValue(baseKey, backup.RelativeSubKey, backup.ValueName);
        if (probe.Error is not null)
        {
            error = $"não foi possível verificar a leitura ({probe.Error})";
            return false;
        }

        if (!backup.Existed)
        {
            if (!probe.Existed)
            {
                error = null;
                return true;
            }

            error = "valor deveria ter sido removido, mas ainda existe";
            return false;
        }

        if (
            !TryDeserializeValue(
                backup.ValueKind,
                backup.SerializedValue,
                out var expectedKind,
                out var expectedValue,
                out var deserializeError
            )
        )
        {
            error = deserializeError ?? "backup inválido";
            return false;
        }

        if (!probe.Existed)
        {
            error = "valor restaurado não encontrado";
            return false;
        }

        if (probe.Kind != expectedKind)
        {
            error = $"tipo divergente (esperado {expectedKind}, obtido {probe.Kind})";
            return false;
        }

        if (!ValuesEqual(expectedKind, expectedValue!, probe.Value!))
        {
            error = "conteúdo restaurado diverge do backup original";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TrySerializeValue(
        RegistryValueKind kind,
        object rawValue,
        out string? serialized,
        out string? error
    )
    {
        serialized = null;
        error = null;

        switch (kind)
        {
            case RegistryValueKind.DWord when rawValue is int intVal:
                serialized = intVal.ToString(CultureInfo.InvariantCulture);
                return true;
            case RegistryValueKind.QWord when rawValue is long longVal:
                serialized = longVal.ToString(CultureInfo.InvariantCulture);
                return true;
            case RegistryValueKind.String when rawValue is string strVal:
                serialized = strVal;
                return true;
            case RegistryValueKind.ExpandString when rawValue is string expandVal:
                serialized = expandVal;
                return true;
            case RegistryValueKind.MultiString when rawValue is string[] multiVal:
                serialized = JsonSerializer.Serialize(multiVal, _jsonOptions);
                return true;
            case RegistryValueKind.Binary when rawValue is byte[] binaryVal:
                serialized = Convert.ToBase64String(binaryVal);
                return true;
            case RegistryValueKind.None when rawValue is byte[] noneVal:
                serialized = Convert.ToBase64String(noneVal);
                return true;
            default:
                error = $"Tipo de valor do Registro não suportado para backup: {kind}.";
                return false;
        }
    }

    private static bool TryDeserializeValue(
        string? rawKind,
        string? serialized,
        out RegistryValueKind kind,
        out object? value,
        out string? error
    )
    {
        kind = RegistryValueKind.Unknown;
        value = null;
        error = null;

        if (
            string.IsNullOrWhiteSpace(rawKind)
            || serialized is null
            || !Enum.TryParse(rawKind, ignoreCase: false, out kind)
            || !Enum.IsDefined(kind)
        )
        {
            error = $"Tipo de valor de backup inválido: '{rawKind}'.";
            return false;
        }

        try
        {
            switch (kind)
            {
                case RegistryValueKind.DWord:
                    value = int.Parse(serialized, CultureInfo.InvariantCulture);
                    return true;
                case RegistryValueKind.QWord:
                    value = long.Parse(serialized, CultureInfo.InvariantCulture);
                    return true;
                case RegistryValueKind.String:
                case RegistryValueKind.ExpandString:
                    value = serialized;
                    return true;
                case RegistryValueKind.MultiString:
                    var multi = JsonSerializer.Deserialize<string[]>(serialized, _jsonOptions);
                    if (multi is null || multi.Any(static s => s is null))
                    {
                        error = "Valor MultiString nulo ou com elemento nulo no backup.";
                        return false;
                    }

                    value = multi;
                    return true;
                case RegistryValueKind.Binary:
                case RegistryValueKind.None:
                    value = Convert.FromBase64String(serialized);
                    return true;
                default:
                    error = $"Tipo de valor de backup não suportado: '{kind}'.";
                    return false;
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or JsonException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool ValuesEqual(RegistryValueKind kind, object expected, object actual) =>
        kind switch
        {
            RegistryValueKind.DWord => expected is int e && actual is int a && e == a,
            RegistryValueKind.QWord => expected is long e && actual is long a && e == a,
            RegistryValueKind.String or RegistryValueKind.ExpandString => expected is string e
                && actual is string a
                && string.Equals(e, a, StringComparison.Ordinal),
            RegistryValueKind.MultiString => expected is string[] e
                && actual is string[] a
                && e.SequenceEqual(a, StringComparer.Ordinal),
            RegistryValueKind.Binary or RegistryValueKind.None => expected is byte[] e
                && actual is byte[] a
                && e.AsSpan().SequenceEqual(a),
            _ => false,
        };

    private string FullSubKeyPath(string relativeSubKey) =>
        string.IsNullOrEmpty(relativeSubKey)
            ? _policyBaseSubKey
            : $"{_policyBaseSubKey.TrimEnd('\\')}\\{relativeSubKey.TrimStart('\\')}";

    private static string DescribeTarget(RegistryValueBackup backup) =>
        string.IsNullOrEmpty(backup.RelativeSubKey)
            ? backup.ValueName
            : $@"{backup.RelativeSubKey}\{backup.ValueName}";

    private static string ResolveStorePath(string? undoStorePath) =>
        string.IsNullOrWhiteSpace(undoStorePath) ? DefaultUndoStorePath : undoStorePath;

    private static UndoReadResult ReadUndoState(string storePath)
    {
        lock (_lock)
        {
            return ReadUndoStateUnsafe(storePath);
        }
    }

    private static UndoReadResult ReadUndoStateUnsafe(string storePath)
    {
        if (!File.Exists(storePath))
            return new UndoReadResult(UndoReadKind.Missing, null, null);

        string json;
        try
        {
            json = File.ReadAllText(storePath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new UndoReadResult(UndoReadKind.Unreadable, null, ex.Message);
        }

        if (string.IsNullOrWhiteSpace(json))
            return new UndoReadResult(UndoReadKind.Corrupt, null, "Arquivo vazio.");

        try
        {
            var parsed = JsonSerializer.Deserialize<WindowsUpdatePolicyUndoState>(
                json,
                _jsonOptions
            );
            if (parsed is null || parsed.Backups is null || parsed.Backups.Count != Targets.Length)
            {
                return new UndoReadResult(
                    UndoReadKind.Corrupt,
                    null,
                    "Campos obrigatórios ausentes ou inválidos."
                );
            }

            var seenTargets = new HashSet<(string RelativeSubKey, string ValueName)>(
                TargetKeyComparer.Instance
            );

            foreach (var backup in parsed.Backups)
            {
                if (
                    backup is null
                    || backup.RelativeSubKey is null
                    || string.IsNullOrWhiteSpace(backup.ValueName)
                )
                {
                    return new UndoReadResult(
                        UndoReadKind.Corrupt,
                        null,
                        "Entrada de backup inválida."
                    );
                }

                var targetKey = (backup.RelativeSubKey, backup.ValueName);
                if (!AllowedTargetKeys.Contains(targetKey))
                {
                    return new UndoReadResult(
                        UndoReadKind.Corrupt,
                        null,
                        $"Entrada de backup fora dos alvos gerenciados: '{DescribeTarget(backup)}'."
                    );
                }

                if (!seenTargets.Add(targetKey))
                {
                    return new UndoReadResult(
                        UndoReadKind.Corrupt,
                        null,
                        $"Entrada de backup duplicada: '{DescribeTarget(backup)}'."
                    );
                }

                if (
                    backup.Existed
                    && !TryDeserializeValue(
                        backup.ValueKind,
                        backup.SerializedValue,
                        out _,
                        out _,
                        out var valueError
                    )
                )
                {
                    return new UndoReadResult(
                        UndoReadKind.Corrupt,
                        null,
                        valueError ?? "Valor serializado inválido no backup."
                    );
                }
            }

            return new UndoReadResult(UndoReadKind.Valid, parsed, null);
        }
        catch (JsonException ex)
        {
            return new UndoReadResult(UndoReadKind.Corrupt, null, ex.Message);
        }
    }

    private sealed class TargetKeyComparer : IEqualityComparer<(string RelativeSubKey, string ValueName)>
    {
        public static readonly TargetKeyComparer Instance = new();

        public bool Equals(
            (string RelativeSubKey, string ValueName) x,
            (string RelativeSubKey, string ValueName) y
        ) =>
            string.Equals(x.RelativeSubKey, y.RelativeSubKey, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.ValueName, y.ValueName, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string RelativeSubKey, string ValueName) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.RelativeSubKey),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.ValueName)
            );
    }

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

    private static void WriteUndoUnsafe(string storePath, WindowsUpdatePolicyUndoState state)
    {
        var fullPath = Path.GetFullPath(storePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var json = JsonSerializer.Serialize(state, _jsonOptions);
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

    private static void TryDeleteUndoFileUnsafe(string storePath)
    {
        try
        {
            if (File.Exists(storePath))
                File.Delete(storePath);
        }
        catch
        {
            // Best-effort cleanup when zero Registry writes succeeded.
        }
    }

    private static T Require<T>(T value, string paramName)
        where T : class => value ?? throw new ArgumentNullException(paramName);

    private sealed record PolicyTarget(string RelativeSubKey, string ValueName, int TargetValue);

    private sealed record RegistryProbeResult(
        bool Existed,
        RegistryValueKind Kind,
        object? Value,
        string? Error
    );

    private enum UndoReadKind
    {
        Missing,
        Valid,
        Corrupt,
        Unreadable,
    }

    private sealed record UndoReadResult(
        UndoReadKind Kind,
        WindowsUpdatePolicyUndoState? State,
        string? Error
    );
}
