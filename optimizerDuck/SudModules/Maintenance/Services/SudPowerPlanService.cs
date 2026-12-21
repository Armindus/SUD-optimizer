using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using optimizerDuck.Common.Helpers;
using optimizerDuck.Domain.Execution;
using optimizerDuck.Domain.Optimizations.Models.Power;
using optimizerDuck.Services.System;
using optimizerDuck.SudModules.Maintenance.Models;

namespace optimizerDuck.SudModules.Maintenance.Services;

/// <summary>
///     Creates or reuses, configures, activates, and cleanly reverts the SUD Ultimate Windows power
///     plan, applying AC+DC performance settings on desktops while keeping DC battery savings on
///     laptops.
/// </summary>
public sealed partial class SudPowerPlanService
{
    /// <summary>Built-in Windows Ultimate Performance power scheme GUID.</summary>
    public static readonly Guid UltimatePerformanceGuid = new(
        "e9a42b02-d5df-448d-aa00-03f14749eb61"
    );

    /// <summary>Built-in Windows High Performance power scheme GUID.</summary>
    public static readonly Guid HighPerformanceGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    /// <summary>Built-in Windows Balanced power scheme GUID.</summary>
    public static readonly Guid BalancedGuid = new("381b4222-f694-41f0-9685-ff5bb260df2e");

    /// <summary>PCI Express power setting subgroup GUID.</summary>
    public static readonly Guid SubgroupPciExpressGuid = new(
        "501a4d13-42af-4429-9fd1-a8218c268e20"
    );

    /// <summary>PCI Express Link State Power Management (ASPM) setting GUID.</summary>
    public static readonly Guid SettingPcieAspmGuid = new("ee12f906-d277-404b-b6da-e5fa1a576df5");

    /// <summary>USB power setting subgroup GUID.</summary>
    public static readonly Guid SubgroupUsbGuid = new("2a737441-1930-4402-8d77-b2bebba308a3");

    /// <summary>USB Selective Suspend setting GUID.</summary>
    public static readonly Guid SettingUsbSelectiveSuspendGuid = new(
        "48e6b7a6-50f5-4782-a5d4-53bb8f07e226"
    );

    /// <summary>Display name assigned to the managed power scheme.</summary>
    public const string SchemeDisplayName = "SUD Ultimate (SUD Optimizer)";

    /// <summary>Description assigned to the managed power scheme.</summary>
    public const string SchemeDescription =
        "Plano de energia otimizado SUD Optimizer: PCIe ASPM Off e Suspensão Seletiva USB desativada em corrente (AC), preservando poupança segura em bateria (DC) em portáteis.";

    private const uint PcieAspmOff = 0;
    private const uint PcieAspmModerate = 1;
    private const uint UsbSuspendDisabled = 0;
    private const uint UsbSuspendEnabled = 1;

    private static readonly Guid[] TemplateFallbackOrder =
    [
        UltimatePerformanceGuid,
        HighPerformanceGuid,
        BalancedGuid,
    ];

    private static readonly TimeSpan PowerCfgTimeout = TimeSpan.FromSeconds(15);
    private static readonly Lock _storeLock = new();
    private static readonly SemaphoreSlim _operationLock = new(1, 1);
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    private readonly Func<Guid?> _getActiveSchemeId;
    private readonly Func<IReadOnlyList<(Guid Id, string Name)>> _listSchemes;
    private readonly Func<Guid, bool> _schemeExists;
    private readonly Func<Guid, Guid, Guid, PowerSource, uint?> _getSettingValue;
    private readonly Func<Guid, Guid, Guid, uint?, uint?, OpResult> _setSetting;
    private readonly Func<Guid, OpResult> _setActiveScheme;
    private readonly Func<Guid, OpResult> _deleteScheme;
    private readonly Func<
        Guid,
        string,
        string,
        CancellationToken,
        Task<(bool Succeeded, Guid? NewSchemeId, string? Error)>
    > _duplicateAndRenameScheme;
    private readonly Func<bool> _isLaptop;
    private readonly ILogger<SudPowerPlanService> _logger;

    /// <summary>Default path for the persisted SUD Ultimate power plan undo state.</summary>
    public static string DefaultUndoStorePath =>
        Path.Combine(Shared.RevertDirectory, "sud-powerplan-undo.json");

    /// <summary>Initializes a new instance wired to live Windows power and hardware services.</summary>
    public SudPowerPlanService(
        PowerPlanService powerPlanService,
        SystemInfoService systemInfoService,
        ILogger<SudPowerPlanService> logger
    )
        : this(
            Require(powerPlanService, nameof(powerPlanService)).GetActiveSchemeId,
            () => powerPlanService.ListSchemes().Select(s => (s.Id, s.Name)).ToList(),
            powerPlanService.SchemeExists,
            powerPlanService.GetSettingValue,
            (schemeId, subgroupId, settingId, acValue, dcValue) =>
                powerPlanService
                    .SetSetting(schemeId, subgroupId, settingId, acValue, dcValue, logger)
                    .Result,
            schemeId => powerPlanService.SetActiveScheme(schemeId, logger).Result,
            schemeId => powerPlanService.DeleteScheme(schemeId, logger),
            DuplicateAndRenameLiveAsync,
            () =>
                Require(systemInfoService, nameof(systemInfoService)).Snapshot.Windows.DeviceKind
                == DeviceKind.Laptop,
            Require(logger, nameof(logger))
        ) { }

    internal SudPowerPlanService(
        Func<Guid?> getActiveSchemeId,
        Func<IReadOnlyList<(Guid Id, string Name)>> listSchemes,
        Func<Guid, bool> schemeExists,
        Func<Guid, Guid, Guid, PowerSource, uint?> getSettingValue,
        Func<Guid, Guid, Guid, uint?, uint?, OpResult> setSetting,
        Func<Guid, OpResult> setActiveScheme,
        Func<Guid, OpResult> deleteScheme,
        Func<
            Guid,
            string,
            string,
            CancellationToken,
            Task<(bool Succeeded, Guid? NewSchemeId, string? Error)>
        > duplicateAndRenameScheme,
        Func<bool> isLaptop,
        ILogger<SudPowerPlanService> logger
    )
    {
        ArgumentNullException.ThrowIfNull(getActiveSchemeId);
        ArgumentNullException.ThrowIfNull(listSchemes);
        ArgumentNullException.ThrowIfNull(schemeExists);
        ArgumentNullException.ThrowIfNull(getSettingValue);
        ArgumentNullException.ThrowIfNull(setSetting);
        ArgumentNullException.ThrowIfNull(setActiveScheme);
        ArgumentNullException.ThrowIfNull(deleteScheme);
        ArgumentNullException.ThrowIfNull(duplicateAndRenameScheme);
        ArgumentNullException.ThrowIfNull(isLaptop);
        ArgumentNullException.ThrowIfNull(logger);

        _getActiveSchemeId = getActiveSchemeId;
        _listSchemes = listSchemes;
        _schemeExists = schemeExists;
        _getSettingValue = getSettingValue;
        _setSetting = setSetting;
        _setActiveScheme = setActiveScheme;
        _deleteScheme = deleteScheme;
        _duplicateAndRenameScheme = duplicateAndRenameScheme;
        _isLaptop = isLaptop;
        _logger = logger;
    }

    /// <summary>
    ///     Reads the current power plan status, active scheme metadata, SUD Ultimate settings, and
    ///     undo availability without throwing on corrupt or unreadable undo files.
    /// </summary>
    public SudPowerPlanStatus GetStatus(string? undoStorePath = null)
    {
        var storePath = ResolveStorePath(undoStorePath);
        var activeSchemeId = _getActiveSchemeId();
        var schemes = _listSchemes();
        var activeSchemeName = ResolveActiveSchemeName(activeSchemeId, schemes);
        var undoState = LoadUndoForRead(storePath);

        var sudSchemeId = FindExistingSudSchemeId(schemes, undoState);
        var isSudActive =
            activeSchemeId.HasValue
            && sudSchemeId.HasValue
            && activeSchemeId.Value == sudSchemeId.Value;

        var settingsSchemeId = sudSchemeId ?? activeSchemeId;
        uint? pcieAc = null;
        uint? pcieDc = null;
        uint? usbAc = null;
        uint? usbDc = null;

        if (settingsSchemeId.HasValue)
        {
            var id = settingsSchemeId.Value;
            pcieAc = _getSettingValue(id, SubgroupPciExpressGuid, SettingPcieAspmGuid, PowerSource.Ac);
            pcieDc = _getSettingValue(id, SubgroupPciExpressGuid, SettingPcieAspmGuid, PowerSource.Dc);
            usbAc = _getSettingValue(
                id,
                SubgroupUsbGuid,
                SettingUsbSelectiveSuspendGuid,
                PowerSource.Ac
            );
            usbDc = _getSettingValue(
                id,
                SubgroupUsbGuid,
                SettingUsbSelectiveSuspendGuid,
                PowerSource.Dc
            );
        }

        return new SudPowerPlanStatus(
            ActiveSchemeId: activeSchemeId,
            ActiveSchemeName: activeSchemeName,
            SudSchemeId: sudSchemeId,
            IsSudUltimateActive: isSudActive,
            HasUndoBaseline: undoState is not null,
            PreviousSchemeId: undoState?.PreviousActiveSchemeId,
            IsLaptop: _isLaptop(),
            PcieAspmAc: pcieAc,
            PcieAspmDc: pcieDc,
            UsbSuspendAc: usbAc,
            UsbSuspendDc: usbDc
        );
    }

    /// <summary>
    ///     Creates (or reuses) the SUD Ultimate power plan, configures PCIe ASPM and USB Selective
    ///     Suspend for desktop or laptop, activates the plan, and saves a first-write-wins undo
    ///     baseline.
    /// </summary>
    public async Task<MaintenanceActionResult> ApplySudUltimateAsync(
        string? undoStorePath = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var storePath = ResolveStorePath(undoStorePath);
            var previousActive = _getActiveSchemeId();
            if (previousActive is null)
            {
                return new MaintenanceActionResult(
                    false,
                    "Não foi possível identificar o plano de energia ativo atual."
                );
            }

            var existingRead = ReadUndoState(storePath);
            if (existingRead.Kind == UndoReadKind.Unreadable)
            {
                return new MaintenanceActionResult(
                    false,
                    $"Não foi possível ler o arquivo de backup do plano de energia: {existingRead.Error}"
                );
            }

            var existingUndo =
                existingRead.Kind == UndoReadKind.Valid ? existingRead.State : null;
            var schemes = _listSchemes();
            var sudSchemeId = FindExistingSudSchemeId(schemes, existingUndo);
            var createdInThisCall = false;
            var createdBySud = false;

            if (sudSchemeId.HasValue)
            {
                createdBySud =
                    existingUndo is not null
                    && existingUndo.SudSchemeId == sudSchemeId.Value
                    && existingUndo.CreatedBySud;
            }
            else
            {
                var (created, newId, createError) = await CreateFromFallbackTemplatesAsync(
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                if (!created || newId is null)
                {
                    return new MaintenanceActionResult(
                        false,
                        createError ?? "Não foi possível criar o plano de energia SUD Ultimate."
                    );
                }

                sudSchemeId = newId.Value;
                createdInThisCall = true;
                createdBySud = true;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                if (createdInThisCall)
                    TryDeleteCreatedScheme(sudSchemeId.Value);
                cancellationToken.ThrowIfCancellationRequested();
            }

            var isLaptop = _isLaptop();
            var appliedSettings = new List<string>();
            var skippedSettings = new List<string>();

            var pcieDcTarget = isLaptop ? PcieAspmModerate : PcieAspmOff;
            var pcieResult = _setSetting(
                sudSchemeId.Value,
                SubgroupPciExpressGuid,
                SettingPcieAspmGuid,
                PcieAspmOff,
                pcieDcTarget
            );
            if (pcieResult.Ok)
            {
                appliedSettings.Add(isLaptop ? "PCIe ASPM (AC=Off, DC=Moderado)" : "PCIe ASPM (Off)");
            }
            else
            {
                _logger.LogWarning(
                    "Could not configure PCIe ASPM on scheme {SchemeId}: {Error}",
                    sudSchemeId.Value,
                    pcieResult.Error
                );
                skippedSettings.Add("PCIe ASPM");
            }

            var usbDcTarget = isLaptop ? UsbSuspendEnabled : UsbSuspendDisabled;
            var usbResult = _setSetting(
                sudSchemeId.Value,
                SubgroupUsbGuid,
                SettingUsbSelectiveSuspendGuid,
                UsbSuspendDisabled,
                usbDcTarget
            );
            if (usbResult.Ok)
            {
                appliedSettings.Add(
                    isLaptop
                        ? "Suspensão Seletiva USB (AC=Desativada, DC=Ativada)"
                        : "Suspensão Seletiva USB (Desativada)"
                );
            }
            else
            {
                _logger.LogWarning(
                    "Could not configure USB Selective Suspend on scheme {SchemeId}: {Error}",
                    sudSchemeId.Value,
                    usbResult.Error
                );
                skippedSettings.Add("Suspensão Seletiva USB");
            }

            var activation = _setActiveScheme(sudSchemeId.Value);
            if (!activation.Ok)
            {
                if (createdInThisCall)
                    TryDeleteCreatedScheme(sudSchemeId.Value);

                return new MaintenanceActionResult(
                    false,
                    $"Não foi possível ativar o plano '{SchemeDisplayName}': {activation.Error ?? "erro desconhecido"}"
                );
            }

            var candidateUndo = new SudPowerPlanUndoState(
                previousActive.Value,
                sudSchemeId.Value,
                createdBySud,
                DateTimeOffset.UtcNow
            );

            bool persistedUndo;
            try
            {
                persistedUndo = PersistUndoFirstWriteWins(
                    storePath,
                    candidateUndo,
                    createdInThisCall
                );
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var rollbackNote = TryRollbackActivation(
                    previousActive.Value,
                    sudSchemeId.Value,
                    createdInThisCall
                );
                return new MaintenanceActionResult(
                    false,
                    $"Falha ao salvar o backup do plano de energia: {ex.Message}.{rollbackNote}"
                );
            }

            var profileLabel = isLaptop ? "Portátil" : "Desktop";
            var actionLabel = createdInThisCall ? "criado e ativado" : "reutilizado e ativado";
            var details =
                appliedSettings.Count > 0
                    ? $" Ajustes aplicados: {string.Join(", ", appliedSettings)}."
                    : string.Empty;
            var skipped =
                skippedSettings.Count > 0
                    ? $" Não suportados/ocultos neste hardware: {string.Join(", ", skippedSettings)}."
                    : string.Empty;
            var baselineNote = persistedUndo
                ? string.Empty
                : " As definições foram reaplicadas, mas não existia um plano anterior válido para guardar como reversão.";

            return new MaintenanceActionResult(
                true,
                $"Plano '{SchemeDisplayName}' {actionLabel} (perfil {profileLabel}).{details}{skipped}{baselineNote}"
            );
        }
        finally
        {
            _operationLock.Release();
        }
    }

    /// <summary>
    ///     Restores the previously active power plan (falling back to Balanced if deleted), removes
    ///     the SUD scheme when created by SUD, and clears the undo baseline only after restoration.
    /// </summary>
    public async Task<MaintenanceActionResult> RevertSudUltimateAsync(
        string? undoStorePath = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var storePath = ResolveStorePath(undoStorePath);
            var readResult = ReadUndoState(storePath);
            switch (readResult.Kind)
            {
                case UndoReadKind.Missing:
                    return new MaintenanceActionResult(
                        false,
                        "Não existe backup do plano de energia para reverter."
                    );
                case UndoReadKind.Corrupt:
                    return new MaintenanceActionResult(
                        false,
                        $"O arquivo de backup do plano de energia está corrompido e não foi removido: {readResult.Error}"
                    );
                case UndoReadKind.Unreadable:
                    return new MaintenanceActionResult(
                        false,
                        $"Não foi possível ler o arquivo de backup do plano de energia: {readResult.Error}"
                    );
            }

            var undo = readResult.State!;
            var usedBalancedFallback = false;
            Guid targetSchemeId;

            if (_schemeExists(undo.PreviousActiveSchemeId))
            {
                targetSchemeId = undo.PreviousActiveSchemeId;
            }
            else if (_schemeExists(BalancedGuid))
            {
                targetSchemeId = BalancedGuid;
                usedBalancedFallback = true;
            }
            else
            {
                return new MaintenanceActionResult(
                    false,
                    "Não foi possível encontrar o plano anterior nem o plano Equilibrado padrão para restaurar."
                );
            }

            var activation = _setActiveScheme(targetSchemeId);
            if (!activation.Ok)
            {
                return new MaintenanceActionResult(
                    false,
                    $"Não foi possível reativar o plano de energia anterior: {activation.Error ?? "erro desconhecido"}"
                );
            }

            var deleteNote = string.Empty;
            if (
                undo.CreatedBySud
                && undo.SudSchemeId != targetSchemeId
                && _schemeExists(undo.SudSchemeId)
            )
            {
                var deleteResult = _deleteScheme(undo.SudSchemeId);
                if (deleteResult.Ok)
                {
                    deleteNote = " Plano SUD Ultimate removido.";
                }
                else
                {
                    _logger.LogWarning(
                        "Failed to delete SUD Ultimate scheme {SchemeId} during revert: {Error}",
                        undo.SudSchemeId,
                        deleteResult.Error
                    );
                    deleteNote =
                        $" Aviso: não foi possível remover o plano SUD Ultimate ({deleteResult.Error ?? "erro desconhecido"}).";
                }
            }

            try
            {
                DeleteUndoFile(storePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new MaintenanceActionResult(
                    false,
                    $"Plano restaurado, mas não foi possível remover o arquivo de backup: {ex.Message}"
                );
            }

            var restoreText = usedBalancedFallback
                ? "Plano anterior não encontrado; restaurado para Equilibrado."
                : "Plano de energia anterior restaurado com sucesso.";

            return new MaintenanceActionResult(true, $"{restoreText}{deleteNote}");
        }
        finally
        {
            _operationLock.Release();
        }
    }

    internal static Guid? ParseDuplicatedSchemeGuid(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;

        var match = GuidRegex().Match(output);
        if (!match.Success)
            return null;

        return Guid.TryParse(match.Value, out var parsed) ? parsed : null;
    }

    private async Task<(
        bool Succeeded,
        Guid? NewSchemeId,
        string? Error
    )> CreateFromFallbackTemplatesAsync(CancellationToken cancellationToken)
    {
        string? lastError = null;
        foreach (var templateGuid in TemplateFallbackOrder)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (succeeded, newSchemeId, error) = await _duplicateAndRenameScheme(
                    templateGuid,
                    SchemeDisplayName,
                    SchemeDescription,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (succeeded && newSchemeId.HasValue)
                return (true, newSchemeId.Value, null);

            lastError = error;
            _logger.LogWarning(
                "Could not duplicate power scheme template {TemplateGuid}: {Error}",
                templateGuid,
                error ?? "unknown error"
            );
        }

        return (
            false,
            null,
            $"Não foi possível duplicar nenhum plano base do Windows ({lastError ?? "erro desconhecido"})."
        );
    }

    private static Guid? FindExistingSudSchemeId(
        IReadOnlyList<(Guid Id, string Name)> schemes,
        SudPowerPlanUndoState? undoState
    )
    {
        foreach (var (id, name) in schemes)
        {
            if (string.Equals(name, SchemeDisplayName, StringComparison.OrdinalIgnoreCase))
                return id;
        }

        if (undoState is not null && schemes.Any(s => s.Id == undoState.SudSchemeId))
            return undoState.SudSchemeId;

        return null;
    }

    private static string ResolveActiveSchemeName(
        Guid? activeSchemeId,
        IReadOnlyList<(Guid Id, string Name)> schemes
    )
    {
        if (activeSchemeId is null)
            return "Desconhecido";

        foreach (var (id, name) in schemes)
        {
            if (id == activeSchemeId.Value)
                return string.IsNullOrWhiteSpace(name) ? id.ToString("D") : name;
        }

        return activeSchemeId.Value.ToString("D");
    }

    private void TryDeleteCreatedScheme(Guid schemeId)
    {
        try
        {
            var deleteResult = _deleteScheme(schemeId);
            if (!deleteResult.Ok)
            {
                _logger.LogWarning(
                    "Could not clean up newly created power scheme {SchemeId}: {Error}",
                    schemeId,
                    deleteResult.Error
                );
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Unexpected error cleaning up newly created power scheme {SchemeId}",
                schemeId
            );
        }
    }

    private string TryRollbackActivation(
        Guid previousActive,
        Guid sudSchemeId,
        bool createdInThisCall
    )
    {
        try
        {
            var rollback = _setActiveScheme(previousActive);
            if (!rollback.Ok)
                return $" Não foi possível reativar o plano anterior: {rollback.Error}.";

            if (createdInThisCall && previousActive != sudSchemeId)
                TryDeleteCreatedScheme(sudSchemeId);

            return " O plano anterior foi reativado.";
        }
        catch (Exception ex)
        {
            return $" Não foi possível reativar o plano anterior: {ex.Message}.";
        }
    }

    private static string ResolveStorePath(string? undoStorePath) =>
        string.IsNullOrWhiteSpace(undoStorePath) ? DefaultUndoStorePath : undoStorePath;

    private static SudPowerPlanUndoState? LoadUndoForRead(string storePath)
    {
        var result = ReadUndoState(storePath);
        return result.Kind == UndoReadKind.Valid ? result.State : null;
    }

    private static UndoReadResult ReadUndoState(string storePath)
    {
        lock (_storeLock)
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
            var parsed = JsonSerializer.Deserialize<SudPowerPlanUndoState>(json, _jsonOptions);
            if (
                parsed is null
                || parsed.PreviousActiveSchemeId == Guid.Empty
                || parsed.SudSchemeId == Guid.Empty
            )
            {
                return new UndoReadResult(
                    UndoReadKind.Corrupt,
                    null,
                    "Campos obrigatórios ausentes ou inválidos."
                );
            }

            return new UndoReadResult(UndoReadKind.Valid, parsed, null);
        }
        catch (JsonException ex)
        {
            return new UndoReadResult(UndoReadKind.Corrupt, null, ex.Message);
        }
    }

    private static bool PersistUndoFirstWriteWins(
        string storePath,
        SudPowerPlanUndoState candidate,
        bool createdInThisCall
    )
    {
        lock (_storeLock)
        {
            var existing = ReadUndoStateUnsafe(storePath);
            if (existing.Kind == UndoReadKind.Valid)
            {
                if (!createdInThisCall)
                    return true;

                var updated = existing.State! with
                {
                    SudSchemeId = candidate.SudSchemeId,
                    CreatedBySud = true,
                };
                WriteUndoUnsafe(storePath, updated);
                return true;
            }

            if (existing.Kind == UndoReadKind.Unreadable)
                throw new IOException(
                    existing.Error ?? "Não foi possível ler o arquivo de backup existente."
                );

            if (existing.Kind == UndoReadKind.Corrupt)
                PreserveCorruptStoreBackupUnsafe(storePath);

            // Avoid storing a placebo self-referential baseline when SUD Ultimate was already active.
            if (candidate.PreviousActiveSchemeId == candidate.SudSchemeId)
                return false;

            WriteUndoUnsafe(storePath, candidate);
            return true;
        }
    }

    private static void DeleteUndoFile(string storePath)
    {
        lock (_storeLock)
        {
            if (File.Exists(storePath))
                File.Delete(storePath);
        }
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

    private static void WriteUndoUnsafe(string storePath, SudPowerPlanUndoState state)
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

    private static async Task<(
        bool Succeeded,
        Guid? NewSchemeId,
        string? Error
    )> DuplicateAndRenameLiveAsync(
        Guid baseSchemeId,
        string name,
        string description,
        CancellationToken cancellationToken
    )
    {
        var (dupExitCode, dupOutput) = await RunPowerCfgAsync(
                ["-duplicatescheme", baseSchemeId.ToString("D")],
                cancellationToken
            )
            .ConfigureAwait(false);
        if (dupExitCode != 0)
        {
            var error = string.IsNullOrWhiteSpace(dupOutput)
                ? $"powercfg.exe -duplicatescheme falhou com código {dupExitCode}."
                : dupOutput.Trim();
            return (false, null, error);
        }

        var newSchemeId = ParseDuplicatedSchemeGuid(dupOutput);
        if (newSchemeId is null)
        {
            return (
                false,
                null,
                $"Não foi possível interpretar o GUID retornado pelo powercfg.exe: {dupOutput.Trim()}"
            );
        }

        int renameExitCode;
        string renameOutput;
        try
        {
            (renameExitCode, renameOutput) = await RunPowerCfgAsync(
                    ["-changename", newSchemeId.Value.ToString("D"), name, description],
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await TryDeletePowerCfgSchemeAsync(newSchemeId.Value).ConfigureAwait(false);
            throw;
        }

        if (renameExitCode != 0)
        {
            await TryDeletePowerCfgSchemeAsync(newSchemeId.Value).ConfigureAwait(false);

            var error = string.IsNullOrWhiteSpace(renameOutput)
                ? $"powercfg.exe -changename falhou com código {renameExitCode}."
                : renameOutput.Trim();
            return (false, null, error);
        }

        return (true, newSchemeId.Value, null);
    }

    private static async Task TryDeletePowerCfgSchemeAsync(Guid schemeId)
    {
        try
        {
            await RunPowerCfgAsync(["-delete", schemeId.ToString("D")], CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch
        {
            // Best-effort cleanup of unnamed duplicate (bounded by PowerCfgTimeout).
        }
    }

    private static async Task<(int ExitCode, string Output)> RunPowerCfgAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken
    )
    {
        var powercfgPath = Path.Combine(Environment.SystemDirectory, "powercfg.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = powercfgPath,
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
            return (-1, "Não foi possível iniciar o processo powercfg.exe.");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(PowerCfgTimeout);

        using (process)
        {
            Task<string>? stdoutTask = null;
            Task<string>? stderrTask = null;
            try
            {
                stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
                stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

                var stdout = await stdoutTask.ConfigureAwait(false);
                var stderr = await stderrTask.ConfigureAwait(false);
                var combined = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}";
                return (process.ExitCode, combined);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                TryKillProcess(process);
                await ObserveStreamTasksAsync(stdoutTask, stderrTask).ConfigureAwait(false);
                return (-1, "Tempo limite excedido ao executar powercfg.exe.");
            }
            catch (OperationCanceledException)
            {
                TryKillProcess(process);
                await ObserveStreamTasksAsync(stdoutTask, stderrTask).ConfigureAwait(false);
                throw;
            }
            catch (Exception ex)
            {
                TryKillProcess(process);
                await ObserveStreamTasksAsync(stdoutTask, stderrTask).ConfigureAwait(false);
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

    private static T Require<T>(T value, string paramName)
        where T : class => value ?? throw new ArgumentNullException(paramName);

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidRegex();

    private enum UndoReadKind
    {
        Missing,
        Valid,
        Corrupt,
        Unreadable,
    }

    private sealed record UndoReadResult(
        UndoReadKind Kind,
        SudPowerPlanUndoState? State,
        string? Error
    );
}
