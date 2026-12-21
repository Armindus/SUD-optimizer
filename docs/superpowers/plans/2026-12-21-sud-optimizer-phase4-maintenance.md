# SUD Optimizer — Fase 4 (`Manutenção Pro, Energia & Winget`) Implementation Plan

> **For agentic workers:** Execute via **`superpowers:subagent-driven-development`** on branch `feat/sud-optimizer-phase4-maintenance`. Every task uses strict TDD, zero new NuGet packages, zero `.resx` edits, and strict upstream isolation under `optimizerDuck/SudModules/Maintenance/`.

**Goal:** Entregar os 4 utilitários práticos de manutenção inspirados no ecossistema WinUtil — reescritos 100% em C#/.NET nativo, auditáveis, reversíveis onde aplicável e sem scripts remotos (`irm | iex`): Plano de Energia `SUD Ultimate`, Reparação Oficial do Windows (`DISM`/`SFC`/Windows Update/Rede), Windows Update *Só Segurança* (com deteção Home vs Pro) e Instalador/Atualizador nativo `Winget`.

**Architecture:** Todo o código novo vive em `optimizerDuck/SudModules/Maintenance/` (`Models/`, `Services/`, `ViewModels/`, `Views/`), com testes isolados em `optimizerDuck.Test/SudModules/Maintenance/`. Edições no núcleo limitam-se a registos DI em `ApplicationServiceCollectionExtensions.cs` e 1 item de navegação em `MainWindow.xaml`.

**Tech Stack:** .NET 10, C# 13, WPF, WPF-UI 4.3.0, CommunityToolkit.Mvvm, `PowerPlanService` (`powrprof.dll`), `ProcessStartInfo.ArgumentList`, Microsoft Registry APIs, xUnit v3.

---

### Task 1: Plano de Energia `SUD Ultimate` (`SudPowerPlanService`)

**Files:**
- Create: `optimizerDuck/SudModules/Maintenance/Models/MaintenanceModels.cs`
- Create: `optimizerDuck/SudModules/Maintenance/Services/SudPowerPlanService.cs`
- Test: `optimizerDuck.Test/SudModules/Maintenance/SudPowerPlanServiceTests.cs`

**Interfaces & Behavior:**
- `SudPowerPlanService` uses `PowerPlanService` + `SystemInfoService` (with injectable internal seams for unit tests so host power schemes are never mutated).
- Base template resolution: prefers *Ultimate Performance* (`e9a42b02-d5df-448d-aa00-03f14749eb61`), falls back to *High Performance* (`8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c`), then *Balanced* (`381b4222-f694-41f0-9685-ff5bb260df2e`).
- Reuses an existing `"SUD Ultimate (SUD Optimizer)"` scheme instead of duplicating on repeated clicks; configures:
  - PCIe Link State Power Management (`501a4d13-42af-4429-9fd1-a8218c268e20` / `ee12f906-d277-404b-b6da-e5fa1a576df5`): `AC = 0` (Off), `DC = 0` on Desktop or `1` (Moderate) on Laptop.
  - USB Selective Suspend (`2a737441-1930-4402-8d77-b2bebba308a3` / `48e6b7a6-50f5-4782-a5d4-53bb8f07e226`): `AC = 0` (Disabled), `DC = 0` on Desktop or `1` (Enabled) on Laptop.
- First-write-wins undo persisted atomically in `Path.Combine(Shared.RevertDirectory, "sud-powerplan-undo.json")`.
- `RevertAsync`: restores `PreviousActiveSchemeGuid` (fallback to Balanced if deleted), deletes created SUD scheme only when `CreatedBySud == true` and not active, clears undo file on success.

**Review Focus #1:** Desktop vs Laptop DC values, idempotent reuse (no duplicate plans), corrupt/locked undo JSON protection, revert restores previous GUID and refuses to delete active scheme.

---

### Task 2: Caixa de Ferramentas de Reparação do Windows (`WindowsRepairService`)

**Files:**
- Modify: `optimizerDuck/SudModules/Maintenance/Models/MaintenanceModels.cs`
- Create: `optimizerDuck/SudModules/Maintenance/Services/WindowsRepairService.cs`
- Test: `optimizerDuck.Test/SudModules/Maintenance/WindowsRepairServiceTests.cs`

**Interfaces & Behavior:**
- 4 audited operations with streaming `IProgress<string>` and `CancellationToken` (killing child process tree on cancel):
  1. `CheckHealthReadOnly` — `dism.exe /Online /Cleanup-Image /CheckHealth` + `/ScanHealth` (read-only).
  2. `RestoreSystemImageAndSfc` — `dism.exe /Online /Cleanup-Image /RestoreHealth` + `sfc.exe /scannow`.
  3. `ResetWindowsUpdate` — stops `wuauserv`, `bits`, `cryptsvc`, `msiserver` (bounded timeout), non-destructively renames `SoftwareDistribution` and `System32\catroot2` to `*.sud.bak.{yyyyMMddHHmmss}`, and ALWAYS attempts to restart stopped services in `finally`.
  4. `ResetNetworkStack` — `ipconfig.exe /flushdns`, `netsh.exe winsock reset`, `netsh.exe int ip reset` (explicitly marked `RequiresRestart = true`).
- Uses `ProcessStartInfo.ArgumentList` exclusively and injectable internal process/service/filesystem seams for safe unit tests.

**Review Focus #2:** Non-destructive folder rename (never deletes `SoftwareDistribution` blindly), guaranteed service restart in `finally` even if rename fails or cancels, proper exit code + cancellation propagation.

---

### Task 3: Windows Update — Modo "Só Segurança" (`WindowsUpdatePolicyService`)

**Files:**
- Modify: `optimizerDuck/SudModules/Maintenance/Models/MaintenanceModels.cs`
- Create: `optimizerDuck/SudModules/Maintenance/Services/WindowsUpdatePolicyService.cs`
- Test: `optimizerDuck.Test/SudModules/Maintenance/WindowsUpdatePolicyServiceTests.cs`

**Interfaces & Behavior:**
- Zero-placebo edition gate: `Pro`, `Enterprise`, `Education`, `Server` are supported; `Home` returns `IsSupported = false` with an explicit warning explaining Windows Home ignores `WindowsUpdate` deferral policies and refuses to apply placebo registry keys.
- Official Microsoft policy values under `SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate` (+ `\AU`):
  - `DeferFeatureUpdates = 1` (DWORD)
  - `DeferFeatureUpdatesPeriodInDays = 365` (DWORD)
  - `DeferQualityUpdates = 1` (DWORD)
  - `DeferQualityUpdatesPeriodInDays = 4` (DWORD)
  - `AU\NoAutoRebootWithLoggedOnUsers = 1` (DWORD)
- First-write-wins atomic baseline persistence in `Path.Combine(Shared.RevertDirectory, "sud-wu-policy-undo.json")`, storing per-value existence, kind, and previous data; `Revert()` restores previous values or deletes newly created values cleanly.
- Injectable registry root/subkey prefix seam so unit tests execute real Registry I/O against `HKCU\Software\TestOptimizerDuck_WuPolicy_*` and clean up in `Dispose()`.

**Review Focus #3:** Windows Home refusal (zero placebo), exact round-trip apply -> verify -> revert on pre-existing vs absent registry values, first-write-wins baseline preservation across repeated applies.

---

### Task 4: Instalador & Atualizador `Winget` (`WingetCatalogService`)

**Files:**
- Modify: `optimizerDuck/SudModules/Maintenance/Models/MaintenanceModels.cs`
- Create: `optimizerDuck/SudModules/Maintenance/Services/WingetCatalogService.cs`
- Test: `optimizerDuck.Test/SudModules/Maintenance/WingetCatalogServiceTests.cs`

**Interfaces & Behavior:**
- Curated field catalog (~19 verified Winget IDs across *Essenciais*, *Browsers*, *Gaming & Hardware*, *Runtimes*).
- `CheckAvailabilityAsync` probes `winget.exe --version` gracefully (never throws when `winget` is missing).
- `ListUpgradesAsync` parses `winget upgrade --accept-source-agreements` output across EN/PT locales, stripping spinner/progress carriage-return frames (`\r`) and handling column headers + `---` separator + footer counts.
- `InstallPackageAsync(string packageId, ...)` & `UpgradePackageAsync(string packageId, ...)`:
  - Strict ID validation regex `^[A-Za-z0-9][A-Za-z0-9._+\-]{1,120}$` (rejects shell metacharacters, spaces, flags starting with `-`).
  - Invokes `winget.exe` via `ProcessStartInfo.ArgumentList` with `--id <id> --exact --silent --accept-package-agreements --accept-source-agreements`, streaming output lines to `IProgress<string>`.

**Review Focus #4:** Strict package ID validation + `ArgumentList` injection immunity, robust EN/PT/spinner `winget upgrade` parser, missing `winget` graceful degradation.

---

### Task 5: Interface WPF `Manutenção & Winget`, DI, Navegação & Validação Completa

**Files:**
- Create: `optimizerDuck/SudModules/Maintenance/ViewModels/MaintenancePageViewModel.cs`
- Create: `optimizerDuck/SudModules/Maintenance/Views/MaintenancePage.xaml`
- Create: `optimizerDuck/SudModules/Maintenance/Views/MaintenancePage.xaml.cs`
- Modify: `optimizerDuck/ApplicationServiceCollectionExtensions.cs`
- Modify: `optimizerDuck/UI/Windows/MainWindow.xaml`
- Test: `optimizerDuck.Test/SudModules/Maintenance/MaintenancePageViewModelTests.cs`

**Interfaces & Behavior:**
- Sidebar entry **Manutenção & Winget** in `MainWindow.xaml` directly below *NVIDIA & GPU Pro*.
- 4 Fluent 2 / WPF-UI 4.3.0 sections:
  1. Plano de Energia `SUD Ultimate` (status card, Desktop/Laptop badge, Apply/Revert).
  2. Windows Update "Só Segurança" (Edition badge, explicit Home warning InfoBar, Apply/Revert).
  3. Reparação do Windows (4 action cards with explicit `IContentDialogService` confirmation for mutating repairs + Cancel button + live output console).
  4. Instalador & Atualizador `Winget` (availability bar, category filter + curated install cards + *Procurar Atualizações* table with selective upgrade buttons + live log console).
- Thread-safe CTS management (`Lock _ctsLock`, CA2213 clean), non-blocking UI operations, DI graph validation (`ValidateOnBuild` + `ValidateScopes`), Release build (0 warnings / 0 errors), and full CI test suite (`-longRunning 30`).
