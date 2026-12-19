# SUD Optimizer — Plano de Implementação (Fase 1.5: Velocidade/Bufferbloat & Polimento de Rede)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Fechar 100% do módulo **Rede & Router** (`optimizerDuck/SudModules/Network/`) adicionando o **Teste de Velocidade & Bufferbloat** (opt-in, Download/Upload + latência sob carga + nota `A+..F`), o controlo reversível de **Poupança de Energia do Adaptador Wi-Fi**, e todos os polimentos técnicos e de UI pendentes da revisão da Fase 1 antes de avançar para a Fase 3.

**Architecture:** Todo o trabalho vive isolado em `optimizerDuck/SudModules/Network/` e `optimizerDuck.Test/SudModules/Network/`, com uma única linha de registo DI em `ApplicationServiceCollectionExtensions.cs`. O novo `SpeedBufferbloatService` usa `HttpClient` padrão (.NET 10) + probes ICMP injetáveis contra endpoints leves Cloudflare (`10 MB` down / `4 MB` up), garantindo 100% de testabilidade offline com `HttpMessageHandler` falso e zero dependências externas.

**Tech Stack:** C# 13 / .NET 10 (`net10.0-windows`), WPF, WPF-UI 4.3.0, CommunityToolkit.Mvvm, `HttpClient`, `Ping`, `powercfg.exe`, xUnit v3.

**Spec:** [2026-12-19-sud-optimizer-design.md](../specs/2026-12-19-sud-optimizer-design.md)

---

## Global Constraints

- **Isolamento upstream:** todo o código novo/alterado vive em `optimizerDuck/SudModules/Network/` (exceto 1 linha DI em `ApplicationServiceCollectionExtensions.cs`).
- **Zero novas dependências NuGet** e zero alterações em `.resx` (`LanguageManagerTests` e `OptimizationValidationTests` permanecem 100% verdes).
- **Opt-in para tráfego externo pesado:** o teste de Velocidade & Bufferbloat **nunca** corre automaticamente em `RunFullScanAsync`; só executa quando o utilizador clica explicitamente em *Testar Velocidade & Bufferbloat*, respeita `CancellationToken` e tem timeout máximo por etapa.
- **Compilação estrita:** `TreatWarningsAsErrors=true`, `EnforceCodeStyleInBuild=true`, 4 espaços, LF, file-scoped namespaces, `CancellationToken` como último parâmetro em `*Async`.

## Review Focus

1. **Sem ligação à internet, bloqueio de firewall ou cancelamento a meio do teste de velocidade:** `SpeedBufferbloatService` respeita `CancellationToken`, limita tempo por fase (`<= 12 s`) e devolve resultado parcial ou erro gracioso sem lançar exceções não tratadas nem deixar streams abertos *(testado em Task 1 e Task 4)*.
2. **Router a devolver resposta HTTP gigante ou infinita em `FingerprintRouterAsync`:** leitura limitada estritamente a 4096 bytes diretamente no `Stream` (nunca `ReadAsStringAsync` ilimitado) *(testado em Task 3)*.
3. **Ordenação numérica de IPs LAN e DNS IPv6:** `192.168.0.2` aparece antes de `192.168.0.10`, e `DnsBenchmarkService` abre `UdpClient(ip.AddressFamily)` para suportar IPv4 e IPv6 sem `SocketException` *(testado em Task 3)*.
4. **PC sem adaptador Wi-Fi ou plano de energia OEM sem subgrupo Wireless (`19cbb8fa-...`):** leitura de Poupança de Energia Wi-Fi devolve `null` sem erro e a UI desativa o toggle graciosamente *(testado em Task 2 e Task 4)*.
5. **Upload lento (~10–15 Mbps) com bufferbloat real:** payload de upload leve (`4 MB`) evita timeouts em ligações domésticas e calcula a nota `A+..F` + aviso de saturação de upload de forma exata *(testado em Task 1)*.

---

## File Structure

### Criados
- `optimizerDuck/SudModules/Network/Services/SpeedBufferbloatService.cs` — medição de ping/jitter em repouso, download/upload com pings paralelos sob carga, classificação `A+..F` e aviso de saturação de upload.
- `optimizerDuck.Test/SudModules/Network/SpeedBufferbloatServiceTests.cs`
- `optimizerDuck.Test/SudModules/Network/NetworkPageViewModelTests.cs`

### Modificados
- `optimizerDuck/SudModules/Network/Models/NetworkModels.cs` — `BufferbloatGrade`, `SpeedBufferbloatResult`, `WifiPowerSavingMode`, `RoleBadge` em `LanDevice` e `HopDisplay` em `RouteHop`.
- `optimizerDuck/SudModules/Network/Services/WifiDiagnosticsService.cs` — leitura/escrita reversível do modo de poupança de energia do adaptador Wi-Fi (`powercfg` subgroup `19cbb8fa-5279-450e-9fac-8a3d5fedd0c1`, setting `12bbebe6-58d6-4636-95bb-3217ef867c1a`).
- `optimizerDuck/SudModules/Network/Services/DnsBenchmarkService.cs` — paralelização de servidores via `Task.WhenAll` e `new UdpClient(ip.AddressFamily)`.
- `optimizerDuck/SudModules/Network/Services/LanScannerService.cs` — limite de 4 KB no stream HTTP em `FingerprintRouterAsync` e ordenação numérica de octetos IPv4.
- `optimizerDuck/SudModules/Network/ViewModels/NetworkPageViewModel.cs` — comandos `RunSpeedTestCommand` / `CancelSpeedTestCommand`, `ToggleWifiPowerSavingCommand`, exposição de `RouteHops` e estado do teste de velocidade.
- `optimizerDuck/SudModules/Network/Views/NetworkPage.xaml` — Cartão de Velocidade & Bufferbloat, toggle de Poupança Wi-Fi no Cartão 1, lista de saltos no Cartão 2, badges `Router`/`Este PC` no Cartão 4.
- `optimizerDuck/ApplicationServiceCollectionExtensions.cs` — `services.AddSingleton<SpeedBufferbloatService>();`.
- `optimizerDuck.Test/SudModules/Network/DnsBenchmarkServiceTests.cs`
- `optimizerDuck.Test/SudModules/Network/LanScannerServiceTests.cs`
- `optimizerDuck.Test/SudModules/Network/WifiDiagnosticsServiceTests.cs`

---

### Task 1: Serviço de Velocidade & Bufferbloat (`SpeedBufferbloatService`)

**Files:**
- Modify: `optimizerDuck/SudModules/Network/Models/NetworkModels.cs`
- Create: `optimizerDuck/SudModules/Network/Services/SpeedBufferbloatService.cs`
- Test: `optimizerDuck.Test/SudModules/Network/SpeedBufferbloatServiceTests.cs`

**Interfaces:**
- Produces:
  - `enum BufferbloatGrade { Unknown, APlus, A, B, C, D, F }`
  - `record SpeedBufferbloatResult(bool Succeeded, double? IdleLatencyMs, double? IdleJitterMs, double? DownloadMbps, double? DownloadLoadedLatencyMs, double? UploadMbps, double? UploadLoadedLatencyMs, BufferbloatGrade Grade, bool UploadSaturationWarning, string SummaryNote, string? ErrorMessage)`
  - `SpeedBufferbloatService.ComputeJitterMs(IReadOnlyList<double> samples) -> double?`
  - `SpeedBufferbloatService.EvaluateGrade(double? idleMs, double? downloadLoadedMs, double? uploadLoadedMs) -> BufferbloatGrade`
    - `maxDelta = max(downloadLoaded - idle, uploadLoaded - idle)` (clamped `>= 0`):
      - `< 5` -> `APlus`, `< 30` -> `A`, `< 60` -> `B`, `< 150` -> `C`, `< 300` -> `D`, `>= 300` -> `F`; se faltar `idleMs` ou ambas as cargas -> `Unknown`.
  - `SpeedBufferbloatService.HasUploadSaturationRisk(double? uploadMbps, double? idleMs, double? uploadLoadedMs) -> bool` (`uploadMbps < 20.0 || (uploadLoaded - idle) >= 60.0`).
  - `SpeedBufferbloatService.RunTestAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default) -> Task<SpeedBufferbloatResult>`
  - Construtor público `SpeedBufferbloatService()` (`IDisposable`) + construtor `internal` recebendo `HttpClient`, `Func<CancellationToken, Task<double?>> pingProbe`, `int downloadBytes`, `int uploadBytes` para testes 100% offline.

- [ ] **Step 1: Escrever testes unitários que falham em `SpeedBufferbloatServiceTests.cs`**
  - `EvaluateGrade_MapsLatencyDeltasToExpectedGrades` (`[Theory]`: delta 2 -> `APlus`, 15 -> `A`, 45 -> `B`, 110 -> `C`, 220 -> `D`, 400 -> `F`, null idle -> `Unknown`).
  - `ComputeJitterMs_CalculatesMeanConsecutiveDifference` (`[10, 14, 12, 18]` -> `(|4| + |2| + |6|) / 3 = 4.0`).
  - `HasUploadSaturationRisk_FlagsSlowUploadOrHighLoadedDelta` (`14.3 Mbps` -> `true`; `100 Mbps` com delta `80 ms` -> `true`; `100 Mbps` com delta `10 ms` -> `false`).
  - `RunTestAsync_WithMockHttpAndProbe_MeasuresDownloadUploadAndBufferbloatGrade` (Review Focus #5: handler fake devolve payload de 512 KB no GET e aceita POST de 256 KB; ping probe devolve 15 ms em idle, 30 ms em download, 95 ms em upload -> `Succeeded == true`, `DownloadMbps > 0`, `UploadMbps > 0`, `Grade == BufferbloatGrade.C`, `UploadSaturationWarning == true`).
  - `RunTestAsync_WhenNetworkFailsOrCanceled_ReturnsGracefulFailure` (Review Focus #1: `HttpRequestException` devolve `Succeeded == false` com `ErrorMessage` sem lançar; `CancellationToken` cancelado propaga `OperationCanceledException` limpa).

- [ ] **Step 2: Compilar para confirmar falha (RED)**
  Run: `dotnet build optimizerDuck.slnx -c Release --no-restore -m:1 /p:UseSharedCompilation=false`
  Expected: FAIL.

- [ ] **Step 3: Implementar `BufferbloatGrade`, `SpeedBufferbloatResult` e `SpeedBufferbloatService.cs`**
  - Endpoints Cloudflare padrão: `https://speed.cloudflare.com/__down?bytes=10000000` (10 MB) e `https://speed.cloudflare.com/__up` (4 MB de bytes pseudo-aleatórios em `ByteArrayContent`).
  - Durante download e upload, correr loop paralelo de ping a cada 250 ms ligado a um `CancellationTokenSource` local cancelado assim que a transferência termina (`await` com `ConfigureAwaitOptions.SuppressThrowing` para zero tarefas não observadas).
  - Timeout por etapa: 12 s.

- [ ] **Step 4: Compilar e correr testes**
  Run: `dotnet build optimizerDuck.slnx -c Release --no-restore -m:1 /p:UseSharedCompilation=false; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -class "*SpeedBufferbloatServiceTests*"`
  Expected: PASS (100%).

- [ ] **Step 5: Commit**
  `feat(network): add opt-in speed and bufferbloat diagnostic service with offline tests`

---

### Task 2: Controlo Reversível de Poupança de Energia do Adaptador Wi-Fi (`WifiDiagnosticsService`)

**Files:**
- Modify: `optimizerDuck/SudModules/Network/Models/NetworkModels.cs`
- Modify: `optimizerDuck/SudModules/Network/Services/WifiDiagnosticsService.cs`
- Test: `optimizerDuck.Test/SudModules/Network/WifiDiagnosticsServiceTests.cs`

**Interfaces:**
- Produces:
  - `enum WifiPowerSavingMode { MaximumPerformance = 0, LowPowerSaving = 1, MediumPowerSaving = 2, MaximumPowerSaving = 3 }`
  - `WifiStatus` atualizado com `WifiPowerSavingMode? WifiPowerSavingMode = null` (default `null` mantém compatibilidade de assinatura).
  - `WifiDiagnosticsService.ParsePowerSettingHexIndex(string? powercfgOutput) -> int?` (generaliza `ParseUsbSuspendActive`).
  - `WifiDiagnosticsService.ParseWifiPowerSavingMode(string? powercfgOutput) -> WifiPowerSavingMode?` (`0..3` -> enum, outro/vazio -> `null`).
  - `WifiDiagnosticsService.SetWifiPowerSavingModeAsync(WifiPowerSavingMode mode, CancellationToken cancellationToken = default) -> Task<bool>` (aplica AC/DC no `SCHEME_CURRENT` para subgroup `19cbb8fa-5279-450e-9fac-8a3d5fedd0c1`, setting `12bbebe6-58d6-4636-95bb-3217ef867c1a` + `/setactive SCHEME_CURRENT`).

- [ ] **Step 1: Adicionar testes em `WifiDiagnosticsServiceTests.cs`**
  - `ParseWifiPowerSavingMode_HexValues0To3_MapsCorrectEnum` (`0x00000000 -> MaximumPerformance`, `0x00000002 -> MediumPowerSaving`, `0x00000003 -> MaximumPowerSaving`).
  - `ParseWifiPowerSavingMode_UnsupportedOrEmptyOutput_ReturnsNull` (Review Focus #4).

- [ ] **Step 2: Compilar para confirmar falha (RED)**

- [ ] **Step 3: Implementar leitura/escrita em `WifiDiagnosticsService.cs`**
  - Em `GetCurrentStatusAsync`: correr `powercfg /q SCHEME_CURRENT 19cbb8fa-5279-450e-9fac-8a3d5fedd0c1 12bbebe6-58d6-4636-95bb-3217ef867c1a` em paralelo com `netsh` e USB suspend, populando `WifiPowerSavingMode`.

- [ ] **Step 4: Compilar e correr testes**
  Run: `dotnet build optimizerDuck.slnx -c Release --no-restore -m:1 /p:UseSharedCompilation=false; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -class "*WifiDiagnosticsServiceTests*"`
  Expected: PASS (100%).

- [ ] **Step 5: Commit**
  `feat(network): add reversible Wi-Fi adapter power saving mode detection and control`

---

### Task 3: Polimentos Técnicos de Fase 1 (`DnsBenchmarkService` & `LanScannerService`)

**Files:**
- Modify: `optimizerDuck/SudModules/Network/Models/NetworkModels.cs` (`LanDevice.RoleBadge`, `RouteHop.DisplayLine`)
- Modify: `optimizerDuck/SudModules/Network/Services/DnsBenchmarkService.cs`
- Modify: `optimizerDuck/SudModules/Network/Services/LanScannerService.cs`
- Test: `optimizerDuck.Test/SudModules/Network/DnsBenchmarkServiceTests.cs`
- Test: `optimizerDuck.Test/SudModules/Network/LanScannerServiceTests.cs`

**Interfaces:**
- `LanScannerService.CompareIpv4Numeric(string? a, string? b) -> int` (compara 32-bit big-endian IPv4, fallback `StringComparer.Ordinal`).
- `LanScannerService.FingerprintRouterAsync`: lê no máximo 4096 bytes diretamente do `Stream` via `response.Content.ReadAsStreamAsync(timeoutCts.Token)` com buffer fixo de 4096 bytes (sem alocar o corpo inteiro!).
- `DnsBenchmarkService.RunBenchmarkAsync`: executa `Task.WhenAll(targets.Select(...))` preservando a ordem original dos alvos; `QuerySingleUdpAsync` usa `new UdpClient(ip.AddressFamily)`.

- [ ] **Step 1: Adicionar testes em `LanScannerServiceTests.cs` e `DnsBenchmarkServiceTests.cs`**
  - `CompareIpv4Numeric_OrdersDot2BeforeDot10` (`192.168.0.2 < 192.168.0.10 < 192.168.0.100`).
  - `FingerprintRouterAsync_OversizedResponseBody_CapsReadAt4KbAndStillDetectsVendor` (Review Focus #2: `HttpMessageHandler` devolve stream de 1 MB com `TP-Link` nos primeiros 200 bytes -> deteta `TP-Link` lendo `<= 4096` bytes do stream).
  - `LanDevice_RoleBadge_ReturnsRouterOrLocalMachine` (`IsGateway -> "Router"`, `IsLocalMachine -> "Este PC"`, outro -> `""`).
  - `RunBenchmarkAsync_InvalidIpv6AndIpv4Mix_PreservesOrderWithoutThrowing` (Review Focus #3).

- [ ] **Step 2: Compilar para confirmar falha (RED)**

- [ ] **Step 3: Implementar polimentos em `NetworkModels.cs`, `DnsBenchmarkService.cs` e `LanScannerService.cs`**

- [ ] **Step 4: Compilar e correr testes**
  Run: `dotnet build optimizerDuck.slnx -c Release --no-restore -m:1 /p:UseSharedCompilation=false; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -namespace "*SudModules.Network*"`
  Expected: PASS (100%).

- [ ] **Step 5: Commit**
  `perf(network): parallelize DNS benchmark, add IPv6 socket support, cap router HTTP read at 4KB and sort LAN IPs numerically`

---

### Task 4: UI `Rede & Router` (Bufferbloat, Poupança Wi-Fi, Saltos de Rota & Badges LAN) + Testes ViewModel

**Files:**
- Modify: `optimizerDuck/SudModules/Network/ViewModels/NetworkPageViewModel.cs`
- Modify: `optimizerDuck/SudModules/Network/Views/NetworkPage.xaml`
- Modify: `optimizerDuck/ApplicationServiceCollectionExtensions.cs`
- Test: `optimizerDuck.Test/SudModules/Network/NetworkPageViewModelTests.cs`

**Interfaces:**
- Consumes: `SpeedBufferbloatService`, `WifiDiagnosticsService`, `DoubleNatAnalyzer`, `DnsBenchmarkService`, `LanScannerService`.
- Produces:
  - Em `NetworkPageViewModel`:
    - `ObservableCollection<RouteHop> RouteHops`
    - `WifiPowerSavingMaxPerformance` (`bool`) + `HasWifiPowerSavingInfo` (`bool`) + `CanToggleWifiPowerSaving` + `ToggleWifiPowerSavingCommand`
    - `IsRunningSpeedTest` (`bool`), `CanRunSpeedTest`, `SpeedTestProgressMessage`, `SpeedTestResult` (`SpeedBufferbloatResult?`), `SpeedGradeDisplay`, `SpeedSummaryHeadline`, `SpeedDetailsLine`, `SpeedSeverity` (`InfoBarSeverity`), `RunSpeedTestCommand`, `CancelSpeedTestCommand`
    - `OnNavigatedFrom()` e `Dispose()` cancelam tanto `_scanCts` como `_speedTestCts`.
  - Em `NetworkPage.xaml`:
    - Cartão 1: 2º toggle *Poupança Wi-Fi* (`Máximo Desempenho` / `Poupança`).
    - Cartão 2: lista compacta de `RouteHops` (salto, IP, latência ms) sob o `InfoBar` NAT.
    - Cartão 4: badge sutil (`SubtlePillStyle`) mostrando `Router` ou `Este PC` na linha LAN.
    - **Cartão 5 — Teste de Velocidade & Bufferbloat**: botão opt-in *Testar Velocidade & Bufferbloat* + botão *Cancelar*, métricas Download/Upload/Ping Repouso/Sob Carga e `InfoBar` com nota `A+..F` e aviso de saturação de upload.

- [ ] **Step 1: Escrever testes unitários em `NetworkPageViewModelTests.cs`**
  - `RunSpeedTestCommand_Success_PopulatesMetricsAndShowsGrade`
  - `RunSpeedTestCommand_Failure_ShowsErrorStateWithoutThrowing`
  - `ToggleWifiPowerSavingCommand_WhenUnavailable_IsDisabled` (Review Focus #4)
  - `AddServiceGraph_ResolvesSpeedBufferbloatAndNetworkPageViewModel`

- [ ] **Step 2: Compilar para confirmar falha (RED)**

- [ ] **Step 3: Implementar alterações em `NetworkPageViewModel.cs`, `NetworkPage.xaml` e `ApplicationServiceCollectionExtensions.cs`**

- [ ] **Step 4: Verificação final completa (`Release` build + testes)**
  Run:
  ```powershell
  dotnet build optimizerDuck.slnx -c Release --no-restore -m:1 /p:UseSharedCompilation=false
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -namespace "*SudModules*"
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -class "*DependencyInjectionTests*"
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -class "*LanguageManagerTests*"
  ```
  Expected: 0 warnings, 0 errors, 100% PASS.

- [ ] **Step 5: Commit**
  `feat(network): integrate speed/bufferbloat test, Wi-Fi power toggle, route hops and LAN badges in NetworkPage`
