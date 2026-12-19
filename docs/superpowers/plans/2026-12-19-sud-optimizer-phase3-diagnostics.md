# SUD Optimizer — Plano de Implementação (Fase 3: Scan Automático, Score Antes/Depois, Escudo Visual, Radar CPU & Relatório HTML/MD)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Implementar o módulo completo **Diagnóstico & Relatório** em `optimizerDuck/SudModules/Diagnostics/` — agregando os dados reais do sistema e das Fases 1 e 2 num **Scan Automático**, **Score de Saúde 0–100 Antes/Depois** com gestão de sessões de cliente, **Escudo de Apps Visuais** ligado aos tweaks do núcleo, **Radar de "Ladrões de CPU" & Duplicados** 100% reversível, e **Exportador de Relatório HTML (offline com logo SUDweb em base64) + Markdown**.

**Architecture:** Todo o código novo vive isolado em `optimizerDuck/SudModules/Diagnostics/` (`Models/`, `Services/`, `ViewModels/`, `Views/`) e `optimizerDuck.Test/SudModules/Diagnostics/`. Os pontos de ligação no núcleo upstream mantêm-se mínimos: DI (`ApplicationServiceCollectionExtensions.cs`), item de navegação (`MainWindow.xaml`), hook protetor do Escudo Visual no diálogo de confirmação (`OptimizationCategoryViewModel.cs` + `.Dialogs.cs`), e recurso embutido `Assets\Sud\sud-logo-report.png` (`optimizerDuck.csproj`) para exportação HTML 100% offline.

**Tech Stack:** C# 13 / .NET 10 (`net10.0-windows`), WPF, WPF-UI 4.3.0, CommunityToolkit.Mvvm, `System.Text.Json`, `System.Net.WebUtility` (HTML encoding), `ServiceProcessService` / `ScheduledTaskService`, xUnit v3.

**Spec:** [2026-12-19-sud-optimizer-design.md](../specs/2026-12-19-sud-optimizer-design.md)

---

## Global Constraints

- **Isolamento upstream:** todo o código novo vive em `optimizerDuck/SudModules/Diagnostics/` e `optimizerDuck/Assets/Sud/sud-logo-report.png`. Alterações no núcleo limitam-se a DI, entrada lateral em `MainWindow.xaml`, hook de confirmação do *Escudo Visual* em `OptimizationCategoryViewModel`, e `<EmbeddedResource>` do logo no `.csproj`.
- **Zero novas dependências NuGet** e zero alterações em `.resx` (`LanguageManagerTests` e `OptimizationValidationTests` permanecem 100% verdes).
- **Zero pontos inventados ("zero placebo"):** cada dedução do Score 0–100 resulta de uma medição real verificável com valor medido, objetivo/ganho esperado e ação recomendada; hardware desconhecido/não aplicável (ex: AMD/Intel sem `nvidia-smi` ou Desktop sem Wi-Fi) **nunca** penaliza o Score.
- **Segurança absoluta em relatórios e undo:** todo texto de hardware/apps/discos exportado em HTML passa por `WebUtility.HtmlEncode` (zero XSS/HTML quebrado); toda desativação do *Radar CPU* persiste baseline *first-write-wins* em `%LocalAppData%\optimizerDuck\Revert\sud-radar-undo.json` com rollback/reversão em 1 clique.
- **Compilação estrita:** `TreatWarningsAsErrors=true`, `EnforceCodeStyleInBuild=true`, 4 espaços, LF, file-scoped namespaces, `CancellationToken` como último parâmetro em `*Async`.

## Review Focus

1. **PC sem GPU NVIDIA (AMD/Intel) ou sem Wi-Fi (Ethernet apenas) durante o Scan Automático:** `HealthScoreCalculator` atribui pontuação máxima aos pilares não aplicáveis (ou ignora deduções N/A) — nunca penaliza o utilizador por não ter placa NVIDIA ou placa Wi-Fi *(testado em Task 3)*.
2. **Escudo Visual com `TranslucentTB` / `Rainmeter` detetado no momento de aplicar `DisableVisualEffects` ou `DisableBackgroundApps`:** diálogo protetor abre com *Cancelar* como botão padrão e só permite aplicar mediante confirmação explícita; ao **reverter** o tweak, o escudo **não** interrompe o utilizador *(testado em Task 1)*.
3. **Sessões Antes/Depois com re-scans consecutivos e botão "Nova Sessão":** o 1º scan grava o snapshot `Before` (preservado nos re-scans seguintes como `After` para mostrar o delta real); "Nova Sessão" arquiva/substitui o baseline para começar num novo PC ou nova manutenção; JSON corrompido/bloqueado nunca crasha a app *(testado em Task 3)*.
4. **Exportação HTML offline com nomes de hardware/apps contendo `<`, `>`, `&`, `"` ou sem ficheiro de logo no disco:** o logo vem do `EmbeddedResource` no assembly (100% portátil em `.exe` único), todos os campos dinâmicos são codificados com `WebUtility.HtmlEncode` e o HTML não faz qualquer pedido externo (`http://`/`https://` CDN) *(testado em Task 4)*.
5. **Radar CPU em serviços/tarefas protegidos ou ausentes:** tentar desativar um serviço/tarefa que não existe ou com `AccessDenied` devolve resultado gracioso sem gravar undo falso nem lançar exceção; clicar Desativar duas vezes preserva o modo de arranque original (*first-write-wins*) *(testado em Task 2)*.

---

## File Structure

### Criados (`optimizerDuck/SudModules/Diagnostics/` + `optimizerDuck.Test/SudModules/Diagnostics/`)
- `optimizerDuck/Assets/Sud/sud-logo-report.png` — cópia de `C:\SUDweb Work\logo-transparent.png` embutida como `EmbeddedResource` para relatórios HTML offline.
- `optimizerDuck/SudModules/Diagnostics/Models/DiagnosticModels.cs` — records/enums imutáveis (`VisualAppMatch`, `VisualShieldAlert`, `CpuHogItem`, `DuplicateAppGroup`, `HealthPillar`, `FindingSeverity`, `HealthFinding`, `PillarScore`, `DiagnosticSnapshot`, `MetricDelta`, `HealthComparisonReport`, `DiagnosticSession`).
- `optimizerDuck/SudModules/Diagnostics/Services/VisualAppShieldService.cs` — deteção de `TranslucentTB`, `Rainmeter`, `TrafficMonitor`, `Wallpaper Engine`, `StartAllBack` e avaliação de proteção por `optimizationId`.
- `optimizerDuck/SudModules/Diagnostics/Services/CpuHogRadarService.cs` — catálogo curado de ladrões de CPU (serviços + tarefas agendadas), detetor de software duplicado e desativação/reversão com `sud-radar-undo.json`.
- `optimizerDuck/SudModules/Diagnostics/Services/HealthScoreCalculator.cs` — função pura `Evaluate(DiagnosticSnapshot) -> HealthEvaluation` e `Compare(DiagnosticSnapshot before, DiagnosticSnapshot after) -> HealthComparisonReport`.
- `optimizerDuck/SudModules/Diagnostics/Services/DiagnosticSessionStore.cs` — persistência atómica de sessões Antes/Depois em `%LocalAppData%\optimizerDuck\Sessions\current-session.json` (com suporte a *Nova Sessão*).
- `optimizerDuck/SudModules/Diagnostics/Services/SystemHealthScannerService.cs` — orquestrador de **Scan Automático** em background agregando `SystemInfoService`, `NvidiaTelemetryService`, `WifiDiagnosticsService`, `DoubleNatAnalyzer`, `DnsBenchmarkService`, `VisualAppShieldService`, `CpuHogRadarService` e `NvidiaShaderCacheService` + estado do Pagefile.
- `optimizerDuck/SudModules/Diagnostics/Services/DiagnosticReportExporter.cs` — gerador de relatório autocontido `.html` (com logo SUDweb em base64 e CSS embutido) e `.md`.
- `optimizerDuck/SudModules/Diagnostics/ViewModels/DiagnosticsPageViewModel.cs` — ViewModel assíncrono (`ViewModel`, `IDisposable`) com scan automático, re-scan, nova sessão, radar CPU (desativar/reverter), exportação HTML/MD e navegação rápida para páginas de correção.
- `optimizerDuck/SudModules/Diagnostics/Views/DiagnosticsPage.xaml` (+ `.xaml.cs`) — UI Fluent/WPF-UI coerente com `NetworkPage` e `NvidiaPage`.
- `optimizerDuck.Test/SudModules/Diagnostics/VisualAppShieldServiceTests.cs`
- `optimizerDuck.Test/SudModules/Diagnostics/CpuHogRadarServiceTests.cs`
- `optimizerDuck.Test/SudModules/Diagnostics/HealthScoreCalculatorTests.cs`
- `optimizerDuck.Test/SudModules/Diagnostics/DiagnosticReportExporterTests.cs`
- `optimizerDuck.Test/SudModules/Diagnostics/DiagnosticsPageViewModelTests.cs`

### Modificados (pontos mínimos no núcleo)
- `optimizerDuck/optimizerDuck.csproj` — `<EmbeddedResource Include="Assets\Sud\sud-logo-report.png" />`.
- `optimizerDuck/UI/ViewModels/Optimizer/OptimizationCategoryViewModel.cs` & `.Dialogs.cs` — hook de confirmação do *Escudo Visual* ao aplicar `DisableVisualEffects` / `DisableBackgroundApps` quando apps visuais estão ativas/instaladas.
- `optimizerDuck/ApplicationServiceCollectionExtensions.cs` — registo DI singleton dos serviços, `DiagnosticsPageViewModel` e `DiagnosticsPage`.
- `optimizerDuck/UI/Windows/MainWindow.xaml` — entrada de navegação **Diagnóstico & Relatório** (ícone `ShieldCheckmark24`) no grupo SUD Optimizer (acima de *Rede & Router*).

---

### Task 1: Modelos de Diagnóstico & Escudo de Apps Visuais (`VisualAppShieldService`)

**Files:**
- Create: `optimizerDuck/SudModules/Diagnostics/Models/DiagnosticModels.cs`
- Create: `optimizerDuck/SudModules/Diagnostics/Services/VisualAppShieldService.cs`
- Modify: `optimizerDuck/UI/ViewModels/Optimizer/OptimizationCategoryViewModel.cs`
- Modify: `optimizerDuck/UI/ViewModels/Optimizer/OptimizationCategoryViewModel.Dialogs.cs`
- Test: `optimizerDuck.Test/SudModules/Diagnostics/VisualAppShieldServiceTests.cs`

**Interfaces:**
- Produces:
  - `record VisualAppMatch(string AppName, string ProcessName, bool IsRunning, bool IsInstalled, string Reason)`
  - `record VisualShieldAlert(string OptimizationId, IReadOnlyList<VisualAppMatch> AffectedApps, string WarningTitle, string WarningMessage)`
  - `VisualAppShieldService.DisableVisualEffectsId = "A3D1E8F2-7B4C-4A5D-9E62-8F3A1B7C4D59"`
  - `VisualAppShieldService.DisableBackgroundAppsId = "648EC19A-FDA5-4607-8A7C-148B8B05FB4C"`
  - `VisualAppShieldService.DetectProtectedApps() -> IReadOnlyList<VisualAppMatch>` (com construtor `internal` aceitando `Func<IReadOnlyCollection<string>> getRunningProcesses` e `Func<IReadOnlyCollection<string>> getInstalledDisplayNames` para testes determinísticos!)
  - `VisualAppShieldService.EvaluateProtection(string optimizationId) -> VisualShieldAlert?`

- [ ] **Step 1: Escrever testes unitários que falham em `VisualAppShieldServiceTests.cs`**
  - `DetectProtectedApps_DetectsTranslucentTbRainmeterAndTrafficMonitor` (processos/instalados injetados -> deteta exatamente os 3).
  - `EvaluateProtection_DisableVisualEffectsWithTranslucentTb_ReturnsAlertNamingAffectedApp` (Review Focus #2).
  - `EvaluateProtection_DisableBackgroundAppsWithTranslucentTb_ReturnsAlert`.
  - `EvaluateProtection_UnrelatedOptimizationOrNoVisualApps_ReturnsNull`.

- [ ] **Step 2: Compilar para confirmar falha (RED)**

- [ ] **Step 3: Implementar `DiagnosticModels.cs`, `VisualAppShieldService.cs` e ligar o diálogo protetor em `OptimizationCategoryViewModel`**
  - Em `OptimizationCategoryViewModel` (construtor recebe `VisualAppShieldService? visualAppShield = null` opcional para preservar compatibilidade com testes unitários existentes de `OptimizationCategoryViewModel`!): antes de aplicar (`!isReverting`), se `_visualAppShield?.EvaluateProtection(optimization.Id)` devolver alerta, mostrar `ShowVisualShieldConfirmationAsync(alert)` com `DefaultButton = ContentDialogButton.Close` (*Cancelar*), abortando o toggle caso o utilizador não confirme explicitamente.

- [ ] **Step 4: Compilar e correr testes (`VisualAppShieldServiceTests` + testes existentes de `OptimizationCategoryViewModel`)**
  Run: `dotnet build optimizerDuck.slnx -c Release --no-restore -m:1 /p:UseSharedCompilation=false; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -class "*VisualAppShieldServiceTests*"`
  Expected: PASS (100%).

- [ ] **Step 5: Commit**
  `feat(diagnostics): add Visual App Shield detection and protective confirmation hook`

---

### Task 2: Radar de "Ladrões de CPU" & Software Duplicado (`CpuHogRadarService`)

**Files:**
- Create: `optimizerDuck/SudModules/Diagnostics/Services/CpuHogRadarService.cs`
- Test: `optimizerDuck.Test/SudModules/Diagnostics/CpuHogRadarServiceTests.cs`

**Interfaces:**
- Produces:
  - `enum CpuHogTargetKind { WindowsService, ScheduledTask }`
  - `record CpuHogItem(string Id, string DisplayName, CpuHogTargetKind Kind, string TargetName, string Category, string Reason, bool IsActive, bool HasUndoBaseline)`
  - `record DuplicateAppGroup(string FamilyName, IReadOnlyList<string> InstalledVersions, string Recommendation)`
  - `record CpuHogActionResult(bool Succeeded, string? ErrorMessage)`
  - `CpuHogRadarService`:
    - Catálogo curado de ladrões conhecidos:
      - Serviços: `ESRV_SVC_QUEENCREEK` (Intel Energy Server / Telemetry), `IntelCollectorService`, `IntelTelemetryAgent`, `Razer Chroma SDK Server`, `Razer Chroma SDK Service`, `ArmourySocketServer`
      - Tarefas agendadas: `USER_ESRV_SVC_QUEENCREEK`, `P508PowerAgent_sdk`, `AcPowerNotification`, `Opera GX scheduled Autoupdate`
    - `ScanCpuHogs(string? undoStorePath = null) -> IReadOnlyList<CpuHogItem>`
    - `DetectDuplicateApps(IReadOnlyList<string>? installedAppNames = null) -> IReadOnlyList<DuplicateAppGroup>` (deteta múltiplas entradas da mesma família como `Revo Uninstaller`, múltiplos antivírus de terceiros, múltiplos utilitários RGB sobrepostos).
    - `DisableCpuHogAsync(CpuHogItem item, string? undoStorePath = null, CancellationToken cancellationToken = default) -> Task<CpuHogActionResult>` (first-write-wins em `%LocalAppData%\optimizerDuck\Revert\sud-radar-undo.json`, usando `ServiceProcessService` / `ScheduledTaskService` ou delegates injetáveis para testes).
    - `RevertCpuHogAsync(string itemId, string? undoStorePath = null, CancellationToken cancellationToken = default) -> Task<CpuHogActionResult>`

- [ ] **Step 1: Escrever testes unitários que falham em `CpuHogRadarServiceTests.cs`**
  - `ScanCpuHogs_DetectsActiveIntelAndRazerServicesAndTasks`
  - `DetectDuplicateApps_FlagsMultipleRevoVersionsAndConflictingAntivirus` (`["Revo Uninstaller 2.6.8", "Revo Uninstaller Pro 5.5.4"]` -> 1 grupo duplicado; `["Norton 360", "McAfee LiveSafe"]` -> 1 grupo conflito antivírus).
  - `DisableAndRevertCpuHog_PreservesFirstWriteWinsBaselineAndRestoresOriginalMode` (Review Focus #5: desativar duas vezes preserva o startup mode original `Automatic`, reverter restaura `Automatic` e limpa a chave).
  - `DisableCpuHog_WhenProviderFailsOrAccessDenied_DoesNotSaveUndoBaseline` (Review Focus #5).

- [ ] **Step 2: Compilar para confirmar falha (RED)**

- [ ] **Step 3: Implementar `CpuHogRadarService.cs`**
  - Escrita atómica do `sud-radar-undo.json` sob `Lock` estático (mesmo padrão seguro de `NvidiaUndoStore`: `LoadStrict` em mutações para nunca silenciar erro de lock/corrupção).

- [ ] **Step 4: Compilar e correr testes**
  Run: `dotnet build optimizerDuck.slnx -c Release --no-restore -m:1 /p:UseSharedCompilation=false; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -class "*CpuHogRadarServiceTests*"`
  Expected: PASS (100%).

- [ ] **Step 5: Commit**
  `feat(diagnostics): add reversible CPU hog radar and duplicate software detector`

---

### Task 3: Score de Saúde 0–100, Sessões Antes/Depois & Scan Automático (`HealthScoreCalculator`, `DiagnosticSessionStore`, `SystemHealthScannerService`)

**Files:**
- Create: `optimizerDuck/SudModules/Diagnostics/Services/HealthScoreCalculator.cs`
- Create: `optimizerDuck/SudModules/Diagnostics/Services/DiagnosticSessionStore.cs`
- Create: `optimizerDuck/SudModules/Diagnostics/Services/SystemHealthScannerService.cs`
- Test: `optimizerDuck.Test/SudModules/Diagnostics/HealthScoreCalculatorTests.cs`

**Interfaces:**
- Consumes: `SystemInfoService`, `NvidiaTelemetryService`, `WifiDiagnosticsService`, `DoubleNatAnalyzer`, `DnsBenchmarkService`, `NvidiaShaderCacheService`, `VisualAppShieldService`, `CpuHogRadarService`.
- Produces:
  - `HealthScoreCalculator.Evaluate(DiagnosticSnapshot snapshot) -> HealthEvaluation` (5 pilares: `Gpu` 25 pts, `Network` 20 pts, `SystemPower` 20 pts, `Storage` 15 pts, `ProcessesPrivacy` 20 pts -> Total 0..100, semáforo `Green >= 80`, `Yellow 50..79`, `Red < 50`, lista de `HealthFinding` ordenados por gravidade/pontos).
  - `HealthScoreCalculator.Compare(DiagnosticSnapshot before, DiagnosticSnapshot after) -> HealthComparisonReport` (Score Antes, Score Depois, Delta, e lista de `MetricDelta` medidos: DNS ms, ReBAR BAR1 MiB, P-State, Duplo NAT, Ladrões de CPU ativos, Espaço livre C:, Shader Cache MB).
  - `DiagnosticSessionStore`:
    - `DefaultSessionPath` (`%LocalAppData%\optimizerDuck\Sessions\current-session.json`)
    - `RecordSnapshot(string path, DiagnosticSnapshot snapshot) -> DiagnosticSession` (se não existe `Before`, grava como `Before`; se já existe `Before`, atualiza `After` mantendo `Before` intacto!)
    - `StartNewSession(string path, DiagnosticSnapshot? initialSnapshot = null) -> DiagnosticSession?`
    - `Load(string path) -> DiagnosticSession?`
  - `SystemHealthScannerService.RunAutoScanAsync(CancellationToken cancellationToken = default) -> Task<DiagnosticSnapshot>` (executa probes read-only em paralelo com timeout defensivo, nunca bloqueando a UI nem fazendo tráfego externo pesado).

- [ ] **Step 1: Escrever testes unitários que falham em `HealthScoreCalculatorTests.cs`**
  - `Evaluate_OptimalHealthyPc_ScoresNear100Green` (ReBAR ativo, P8 frio, HAGS ON, sem Duplo NAT, DNS 20 ms, SSD >25% livre, 0 ladrões CPU -> `>= 95`, `Green`).
  - `Evaluate_NonNvidiaEthernetPc_DoesNotPenalizeMissingNvidiaOrWifi` (Review Focus #1: AMD GPU + Ethernet -> 100 pontos sem falsas penalizações).
  - `Evaluate_MultipleRealProblems_ProducesExpectedDeductionsAndFindings` (ReBAR inativo, P0 55°C idle, Duplo NAT, DNS 450 ms, HDD <15% livre, 3 ladrões CPU -> Score `< 60`, todos os achados listados com ganho esperado e página alvo).
  - `Compare_BeforeAndAfterSnapshots_ComputesPositiveDeltaAndMeasuredGains` (`DNS 588 -> 34 ms`, `BAR1 256 -> 8192 MiB`, `P0 -> P8`, `ScoreDelta > 0`).
  - `DiagnosticSessionStore_PreservesBeforeAcrossRescans_AndResetsOnNewSession` (Review Focus #3).

- [ ] **Step 2: Compilar para confirmar falha (RED)**

- [ ] **Step 3: Implementar `HealthScoreCalculator.cs`, `DiagnosticSessionStore.cs` e `SystemHealthScannerService.cs`**

- [ ] **Step 4: Compilar e correr testes**
  Run: `dotnet build optimizerDuck.slnx -c Release --no-restore -m:1 /p:UseSharedCompilation=false; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -class "*HealthScoreCalculatorTests*"`
  Expected: PASS (100%).

- [ ] **Step 5: Commit**
  `feat(diagnostics): add transparent 0-100 health score, Before/After session store and automatic PC scanner`

---

### Task 4: Exportador de Relatório Técnico Antes & Depois (`DiagnosticReportExporter`)

**Files:**
- Create: `optimizerDuck/Assets/Sud/sud-logo-report.png` (copiado de `C:\SUDweb Work\logo-transparent.png`)
- Modify: `optimizerDuck/optimizerDuck.csproj` (`<EmbeddedResource Include="Assets\Sud\sud-logo-report.png" />`)
- Create: `optimizerDuck/SudModules/Diagnostics/Services/DiagnosticReportExporter.cs`
- Test: `optimizerDuck.Test/SudModules/Diagnostics/DiagnosticReportExporterTests.cs`

**Interfaces:**
- Consumes: `DiagnosticSession`, `HealthComparisonReport`, `HealthEvaluation`.
- Produces:
  - `DiagnosticReportExporter.BuildMarkdown(DiagnosticSession session) -> string`
  - `DiagnosticReportExporter.BuildHtml(DiagnosticSession session) -> string` (100% offline: CSS embutido, logo SUDweb em `data:image/png;base64,...` lido do `EmbeddedResource`, zero `<link>`/`<script>` externos, `WebUtility.HtmlEncode` em todos os textos dinâmicos).
  - `DiagnosticReportExporter.ExportToFilesAsync(DiagnosticSession session, string outputDirectory, CancellationToken cancellationToken = default) -> Task<(string HtmlPath, string MarkdownPath)>`

- [ ] **Step 1: Escrever testes unitários que falham em `DiagnosticReportExporterTests.cs`**
  - `BuildHtml_EmbedsBase64Logo_HasNoExternalCdns_AndShowsBeforeAfterScores` (Review Focus #4: contém `data:image/png;base64,`, contém score Antes e Depois, NÃO contém `https://cdn` / `<script src=`).
  - `BuildHtml_EscapesSpecialHtmlCharactersInHardwareAndFindingNames` (Review Focus #4: motherboard `<script>alert(1)</script> & "test"` aparece escapado como `&lt;script&gt;`).
  - `BuildMarkdown_ContainsSummaryTableFindingsAndRevertPath`.

- [ ] **Step 2: Compilar para confirmar falha (RED)**

- [ ] **Step 3: Copiar `sud-logo-report.png`, adicionar `<EmbeddedResource>` no `.csproj` e implementar `DiagnosticReportExporter.cs`**

- [ ] **Step 4: Compilar e correr testes**
  Run: `dotnet build optimizerDuck.slnx -c Release --no-restore -m:1 /p:UseSharedCompilation=false; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -class "*DiagnosticReportExporterTests*"`
  Expected: PASS (100%).

- [ ] **Step 5: Commit**
  `feat(diagnostics): add offline Before/After HTML and Markdown report exporter with embedded SUDweb logo`

---

### Task 5: Interface WPF `Diagnóstico & Relatório`, DI, Navegação e Validação Completa

**Files:**
- Create: `optimizerDuck/SudModules/Diagnostics/ViewModels/DiagnosticsPageViewModel.cs`
- Create: `optimizerDuck/SudModules/Diagnostics/Views/DiagnosticsPage.xaml`
- Create: `optimizerDuck/SudModules/Diagnostics/Views/DiagnosticsPage.xaml.cs`
- Modify: `optimizerDuck/ApplicationServiceCollectionExtensions.cs`
- Modify: `optimizerDuck/UI/Windows/MainWindow.xaml`
- Test: `optimizerDuck.Test/SudModules/Diagnostics/DiagnosticsPageViewModelTests.cs`

**Interfaces:**
- Consumes: `SystemHealthScannerService`, `DiagnosticSessionStore`, `VisualAppShieldService`, `CpuHogRadarService`, `DiagnosticReportExporter`, `INavigationService`, `ISnackbarService`.
- Produces:
  - Página navegável **Diagnóstico & Relatório** no menu lateral do `SUD Optimizer` (logo acima de *Rede & Router*, ícone `ShieldCheckmark24`).
  - `DiagnosticsPageViewModel`:
    - Executa Scan Automático em `InitializeOnceAsync()` (gravando `Before` se não existir sessão ativa, ou `After` se já existir).
    - Comandos: `RunScanCommand` (*Re-Scan / Medir Depois*), `StartNewSessionCommand` (*Nova Sessão / Novo PC*), `DisableCpuHogCommand(CpuHogItem)`, `RevertCpuHogCommand(CpuHogItem)`, `ExportReportCommand` (exporta `.html` + `.md` via picker de pasta ou `Documents\SUD Optimizer Reports\` e notifica com snackbar + opção de abrir HTML), `NavigateToFindingCommand(HealthFinding)`.

- [ ] **Step 1: Escrever testes unitários que falham em `DiagnosticsPageViewModelTests.cs`**
  - `RunScanCommand_FirstScanSetsBefore_SecondScanComputesBeforeAfterDelta`
  - `StartNewSessionCommand_ResetsBaselineToFreshScan`
  - `ExportReportCommand_WritesHtmlAndMarkdownToTempFolder`
  - `AddServiceGraph_RegistersDiagnosticsPageAndResolvesViewModelAndServices`

- [ ] **Step 2: Compilar para confirmar falha (RED)**

- [ ] **Step 3: Implementar `DiagnosticsPageViewModel.cs`, `DiagnosticsPage.xaml` (+ `.xaml.cs`), DI e `MainWindow.xaml`**

- [ ] **Step 4: Verificação completa (`Release` build + toda a suite CI)**
  Run:
  ```powershell
  dotnet build optimizerDuck.slnx -c Release --no-restore -m:1 /p:UseSharedCompilation=false
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -namespace "*SudModules*"
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -class "*OptimizationValidationTests*"
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -class "*LanguageManagerTests*"
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -class "*DependencyInjectionTests*"
  ```
  Expected: 0 warnings, 0 errors, 100% PASS.

- [ ] **Step 5: Commit**
  `feat(diagnostics): add Diagnostics & Report page with auto-scan, Before/After score, CPU hog radar and HTML export`
