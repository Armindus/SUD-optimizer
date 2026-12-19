# SUD Optimizer — Plano de Implementação (Fase 0 + Fase 1: Base, Branding & Rede/Router)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Criar o fork modular `SUD Optimizer` em `C:\SUDweb Work\SUD-Optimizer` com identidade visual SUDweb (emblema SW) e implementar o módulo completo **Rede & Router** (Detetor de Duplo NAT, Benchmark/Troca de DNS reversível sem corte de ligação, Raio-X Wi-Fi/USB e Scan LAN), compilando um `.exe` portátil e testado com xUnit.

**Architecture:** Fork limpo de `itsfatduck/optimizerDuck` (`net10.0-windows`, WPF + WPF UI + DI + xUnit). Todo o código novo fica isolado sob `optimizerDuck/SudModules/Network/` e `optimizerDuck/Assets/Sud/`, com alterações mínimas no núcleo (`App.xaml.cs`, `MainWindow.xaml`, `optimizerDuck.csproj`) para facilitar futuros merges `upstream`. A lógica de parsing, deteção de Duplo NAT, seleção de undo de DNS e validação de sub-rede é isolada em serviços puros testáveis em `optimizerDuck.Test/SudModules/Network/`.

**Tech Stack:** C# 13 / .NET 10 (`net10.0-windows`), WPF, WPF UI (Fluent/Mica), CommunityToolkit.Mvvm, xUnit + Coverlet, Git.

**Spec:** [sud-optimizer-design.md](file:///C:/Users/odnam/.gemini/antigravity/brain/f6c87559-14fc-4028-93eb-ddd51c2a0fd7/sud-optimizer-design.md) *(copiada para `docs/superpowers/specs/2026-12-19-sud-optimizer-design.md` no Task 1)*

> **Nota de Escopo:** Seguindo a decomposição modular, este plano entrega a **v0.1 funcional e testável** (Fase 0 + Fase 1). As Fases 2 (**NVIDIA & GPU Pro**) e 3 (**Diagnóstico, Escudo Visual & Relatório HTML**) terão planos dedicados assim que esta v0.1 estiver validada.

---

## Global Constraints

- **Pasta do projeto:** `C:\SUDweb Work\SUD-Optimizer`
- **Licença:** GNU GPL v3.0 com atribuição explícita a `itsfatduck/optimizerDuck` no `README.md` e na interface *Sobre/Configurações*.
- **Isolamento upstream:** todo o código novo vive em `optimizerDuck/SudModules/...` e `optimizerDuck/Assets/Sud/`; nunca reescrever categorias ou o motor de `Revert` do núcleo.
- **Portabilidade e privacidade:** executável único portátil (`.exe`), zero telemetria, zero tentativa de login ou acesso autenticado a routers.
- **Segurança de rede:** troca de DNS usa apenas alteração de servidores + `flushdns` (nunca `ipconfig /release` ou `/renew`) e persiste estado anterior para reversão total.
- **Branding SUDweb:** emblema circular **SW** recortado de `C:\SUDweb Work\logo-transparent.png` como ícone `.ico`/`.png` da aplicação, com título legível `SUD Optimizer` em Dark e Light Mode.

## Review Focus

1. **PC sem Wi-Fi ou desconectado (só Ethernet / cabo desligado):** `WifiDiagnosticsParser` e `DoubleNatAnalyzer` devem devolver estado `NotApplicable`/`Disconnected` sem exceção.
2. **Router sem HTTP ou com timeout/erro na página inicial:** `RouterFingerprintService` tem timeout máximo de 2 s, nunca segue redirects externos nem faz auth, e devolve `Unknown` de forma graciosa.
3. **DNS anterior em DHCP vs Estático:** `DnsSwitchPlanner` tem de gerar comando de undo `-ResetServerAddresses` quando a interface estava em DHCP, e restaurar a lista exata de IPs quando era estático.
4. **Saída localizada do Windows (PT-PT, PT-BR, EN-US):** `WifiDiagnosticsParser` e `ArpTableParser` devem suportar rótulos PT e EN (ex: `Signal`/`Sinal`, `Channel`/`Canal`, `Receive rate`/`Taxa de receção`) sem quebrar por idioma.
5. **Interfaces virtuais (VPN/Hyper-V/Docker) ou máscaras maiores que `/24`:** `LanSubnetCalculator` deve restringir o scan a no máximo 254 hosts de uma sub-rede IPv4 privada válida e ignorar loopback/link-local.

---

## File Structure

### Criados (isolados em `SudModules` + `Assets/Sud` + testes)
- `docs/superpowers/specs/2026-12-19-sud-optimizer-design.md` — cópia versionada do design aprovado.
- `optimizerDuck/Assets/Sud/sud-icon.ico` — ícone multi-resolução (16/32/48/256 px) gerado a partir do emblema SW de `C:\SUDweb Work\logo-transparent.png`.
- `optimizerDuck/Assets/Sud/sud-emblem.png` — emblema SW transparente para barra lateral/título.
- `optimizerDuck/SudModules/Network/Models/NetworkModels.cs` — records imutáveis (`RouteHop`, `DoubleNatReport`, `DnsBenchmarkResult`, `DnsUndoPlan`, `WifiStatus`, `LanDevice`, `RouterFingerprint`).
- `optimizerDuck/SudModules/Network/Services/DoubleNatAnalyzer.cs` — classificação de IPs privados RFC1918/CGNAT, deteção de Duplo NAT e guia contextual por fabricante de router.
- `optimizerDuck/SudModules/Network/Services/DnsBenchmarkService.cs` — benchmark paralelo de DNS (Atual, `1.1.1.1`, `8.8.8.8`, `9.9.9.9`), planeamento de undo (`DnsUndoPlan`) e aplicação sem `release/renew`.
- `optimizerDuck/SudModules/Network/Services/WifiDiagnosticsService.cs` — parser multi-idioma (PT/EN) de `netsh wlan show interfaces`, deteção de adaptador USB/Suspensão Seletiva USB e toggle reversível.
- `optimizerDuck/SudModules/Network/Services/LanScannerService.cs` — cálculo seguro `/24`, ping sweep assíncrono com `CancellationToken`, parser ARP e mapa OUI embutido de fabricantes comuns + fingerprint HTTP passivo do gateway.
- `optimizerDuck/SudModules/Network/ViewModels/NetworkPageViewModel.cs` — ViewModel (`ObservableObject` / `INavigationAware`) assíncrono com comandos para diagnóstico, troca/reversão de DNS, toggle USB e scan LAN.
- `optimizerDuck/SudModules/Network/Views/NetworkPage.xaml` (+ `.xaml.cs`) — UI Fluent/WPF UI com cartões de Raio-X Wi-Fi, Duplo NAT, Benchmark DNS e Tabela de Dispositivos LAN.
- `optimizerDuck.Test/SudModules/Network/DoubleNatAnalyzerTests.cs`
- `optimizerDuck.Test/SudModules/Network/DnsBenchmarkServiceTests.cs`
- `optimizerDuck.Test/SudModules/Network/WifiDiagnosticsServiceTests.cs`
- `optimizerDuck.Test/SudModules/Network/LanScannerServiceTests.cs`

### Modificados (pontos mínimos de ligação no núcleo upstream)
- `optimizerDuck/optimizerDuck.csproj` — `ApplicationIcon` para `Assets\Sud\sud-icon.ico`, `AssemblyTitle`/`Product` para `SUD Optimizer` (mantendo namespace base compatível).
- `optimizerDuck/App.xaml.cs` — registo DI de `NetworkPage`, `NetworkPageViewModel` e os 4 serviços de `SudModules/Network/Services/`.
- `optimizerDuck/UI/Windows/MainWindow.xaml` (ou equivalente exato após clone) — entrada de navegação **Rede & Router**, ícone SW na TitleBar e título `SUD Optimizer`.
- `README.md` — documentação do fork `SUD Optimizer` com crédito explícito e licença GPL v3.

---

### Task 1: Fase 0 — Ambiente (.NET 10 SDK), Clone, Remotos e Branding SUDweb

**Files:**
- Create: `C:\SUDweb Work\SUD-Optimizer\docs\superpowers\specs\2026-12-19-sud-optimizer-design.md`
- Create: `C:\SUDweb Work\SUD-Optimizer\optimizerDuck\Assets\Sud\sud-icon.ico`
- Create: `C:\SUDweb Work\SUD-Optimizer\optimizerDuck\Assets\Sud\sud-emblem.png`
- Modify: `C:\SUDweb Work\SUD-Optimizer\optimizerDuck\optimizerDuck.csproj`
- Modify: `C:\SUDweb Work\SUD-Optimizer\README.md`

**Interfaces:**
- Consumes: `C:\SUDweb Work\logo-transparent.png`, repositório `https://github.com/itsfatduck/optimizerDuck.git`
- Produces: solução compilável em `C:\SUDweb Work\SUD-Optimizer`, suite `dotnet test` verde e branding SUDweb aplicado.

- [ ] **Step 1: Instalar .NET 10 SDK (se ainda não estiver presente)**
  Run: `winget install --id Microsoft.DotNet.SDK.10 --exact --accept-source-agreements --accept-package-agreements`
  Verify: `dotnet --list-sdks` mostra versão `10.x.x`.

- [ ] **Step 2: Clonar base `itsfatduck/optimizerDuck` para `C:\SUDweb Work\SUD-Optimizer` e configurar `upstream`**
  Clonar o repositório (do fork do utilizador se já criado, ou direto de `https://github.com/itsfatduck/optimizerDuck.git` com `git remote rename origin upstream`), copiar o spec aprovado para `docs/superpowers/specs/2026-12-19-sud-optimizer-design.md`.
  Verify: `git status` limpo e `dotnet test` passa 100% na base original antes de qualquer edição.

- [ ] **Step 3: Gerar `sud-emblem.png` e `sud-icon.ico` a partir de `C:\SUDweb Work\logo-transparent.png`**
  Recortar o emblema circular esquerdo (**SW**) mantendo fundo transparente, exportar `sud-emblem.png` (256×256) e `sud-icon.ico` (frames 16, 32, 48, 256 px) para `optimizerDuck/Assets/Sud/`.
  Verify: ambos os ficheiros existem com tamanho > 0 bytes e dimensões válidas.

- [ ] **Step 4: Aplicar branding mínimo no `.csproj`, TitleBar/About e `README.md` (GPL v3)**
  Atualizar título da janela para `SUD Optimizer`, ícone para `Assets\Sud\sud-icon.ico`, incluir atribuição GPL v3 a `itsfatduck/optimizerDuck` no `README.md` e na página de Configurações/Sobre.
  Verify: `dotnet build` e `dotnet test` passam com 0 erros.

- [ ] **Step 5: Commit**
  ```bash
  git add docs/ optimizerDuck/Assets/Sud/ optimizerDuck/optimizerDuck.csproj README.md
  git commit -m "chore: bootstrap SUD Optimizer fork with SUDweb branding and GPL v3 attribution"
  ```

---

### Task 2: Modelos de Rede e Detetor de Duplo NAT (`DoubleNatAnalyzer`)

**Files:**
- Create: `optimizerDuck/SudModules/Network/Models/NetworkModels.cs`
- Create: `optimizerDuck/SudModules/Network/Services/DoubleNatAnalyzer.cs`
- Test: `optimizerDuck.Test/SudModules/Network/DoubleNatAnalyzerTests.cs`

**Interfaces:**
- Consumes: nenhum serviço anterior.
- Produces:
  - `enum NatTopology { DirectPublic, DoubleNat, CarrierGradeNat, DoubleNatAndCgnat, Disconnected }`
  - `record RouteHop(int HopNumber, string? IpAddress, int? LatencyMs)`
  - `record DoubleNatReport(NatTopology Topology, string? PrimaryGateway, string? UpstreamGateway, string? GuidanceKey)`
  - `DoubleNatAnalyzer.Analyze(IReadOnlyList<RouteHop> hops) -> DoubleNatReport`
  - `DoubleNatAnalyzer.IsPrivateRfc1918(string ip) -> bool`
  - `DoubleNatAnalyzer.IsCgnat(string ip) -> bool`

- [ ] **Step 1: Escrever os testes unitários que falham em `DoubleNatAnalyzerTests.cs`**
  Incluir os casos:
  - `Analyze_TwoPrivateHops_ReturnsDoubleNat` (`192.168.1.1` → `192.168.0.1` → `213.228.177.189` → `DoubleNat`, Primary `192.168.1.1`, Upstream `192.168.0.1`)
  - `Analyze_SinglePrivateThenPublic_ReturnsDirectPublic` (`192.168.0.1` → `213.228.177.189` → `DirectPublic`)
  - `Analyze_PrivateThenCgnat_ReturnsCarrierGradeNat` (`192.168.0.1` → `100.64.10.1` → `CarrierGradeNat`)
  - `Analyze_EmptyOrAllNullHops_ReturnsDisconnected` *(Review Focus #1)*

- [ ] **Step 2: Correr testes para confirmar falha**
  Run: `dotnet test --filter DoubleNatAnalyzerTests`
  Expected: FAIL (tipos ainda não definidos).

- [ ] **Step 3: Implementar `NetworkModels.cs` e `DoubleNatAnalyzer.cs`**
  Implementar deteção de faixas RFC1918 (`10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`) e CGNAT (`100.64.0.0/10`) usando `IPAddress.TryParse` + comparação de bytes, e método assíncrono `TraceAsync(string target, int maxHops, CancellationToken ct)` com `Ping` + `PingOptions(ttl, true)` (sem depender do output localizado de `tracert.exe`!).

- [ ] **Step 4: Correr testes para confirmar sucesso**
  Run: `dotnet test --filter DoubleNatAnalyzerTests`
  Expected: PASS (4/4).

- [ ] **Step 5: Commit**
  ```bash
  git add optimizerDuck/SudModules/Network/ optimizerDuck.Test/SudModules/Network/DoubleNatAnalyzerTests.cs
  git commit -m "feat(network): add Double NAT and CGNAT route analyzer with tests"
  ```

---

### Task 3: Benchmark e Troca de DNS Reversível (`DnsBenchmarkService`)

**Files:**
- Create: `optimizerDuck/SudModules/Network/Services/DnsBenchmarkService.cs`
- Test: `optimizerDuck.Test/SudModules/Network/DnsBenchmarkServiceTests.cs`

**Interfaces:**
- Consumes: `NetworkModels.cs`, `ShellService` / sistema de `Revert` do `optimizerDuck`.
- Produces:
  - `record DnsProviderPreset(string Name, string Primary, string Secondary)` (`Cloudflare 1.1.1.1/1.0.0.1`, `Cloudflare+Google 1.1.1.1/8.8.8.8`, `Google 8.8.8.8/8.8.4.4`, `Quad9 9.9.9.9/149.112.112.112`)
  - `record DnsBenchmarkResult(string Label, string ServerIp, double AverageMs, double MaxMs, bool Succeeded)`
  - `record DnsUndoPlan(string InterfaceAlias, bool WasDhcp, IReadOnlyList<string> PreviousServers, string UndoCommand)`
  - `DnsBenchmarkService.BuildUndoPlan(string interfaceAlias, bool isDhcp, IReadOnlyList<string> currentServers) -> DnsUndoPlan`
  - `DnsBenchmarkService.RunBenchmarkAsync(IReadOnlyList<(string Label, string? ServerIp)> targets, CancellationToken ct) -> IReadOnlyList<DnsBenchmarkResult>`
  - `DnsBenchmarkService.ApplyDnsAsync(string interfaceAlias, DnsProviderPreset preset, CancellationToken ct) -> DnsUndoPlan`

- [ ] **Step 1: Escrever testes unitários que falham em `DnsBenchmarkServiceTests.cs`**
  - `BuildUndoPlan_WhenDhcp_UsesResetServerAddresses` *(Review Focus #3)* — verifica que `UndoCommand` contém `Set-DnsClientServerAddress -InterfaceAlias 'Wi-Fi' -ResetServerAddresses`.
  - `BuildUndoPlan_WhenStatic_RestoresExactPreviousServers` *(Review Focus #3)* — verifica que `UndoCommand` restaura exatamente `('9.9.9.9','149.112.112.112')`.
  - `BuildApplyCommand_NeverContainsReleaseOrRenew` — garante invariante de segurança: o comando de aplicação usa `Set-DnsClientServerAddress` + `ipconfig /flushdns` e **nunca** `release` nem `renew`.

- [ ] **Step 2: Correr testes para confirmar falha**
  Run: `dotnet test --filter DnsBenchmarkServiceTests`
  Expected: FAIL.

- [ ] **Step 3: Implementar `DnsBenchmarkService.cs`**
  Implementar medição via pacotes UDP DNS padrão (porta 53, query `A` para `google.com`/`cloudflare.com` com timeout 2 s — sem spawnar 12 processos PowerShell!) e aplicação via PowerShell/NetTCPIP com registo do `DnsUndoPlan`.

- [ ] **Step 4: Correr testes para confirmar sucesso**
  Run: `dotnet test --filter DnsBenchmarkServiceTests`
  Expected: PASS (3/3).

- [ ] **Step 5: Commit**
  ```bash
  git add optimizerDuck/SudModules/Network/Services/DnsBenchmarkService.cs optimizerDuck.Test/SudModules/Network/DnsBenchmarkServiceTests.cs
  git commit -m "feat(network): add DNS benchmark and safe reversible DNS switcher"
  ```

---

### Task 4: Raio-X Wi-Fi & Suspensão Seletiva USB (`WifiDiagnosticsService`)

**Files:**
- Create: `optimizerDuck/SudModules/Network/Services/WifiDiagnosticsService.cs`
- Test: `optimizerDuck.Test/SudModules/Network/WifiDiagnosticsServiceTests.cs`

**Interfaces:**
- Consumes: `NetworkModels.cs`.
- Produces:
  - `record WifiStatus(bool HasWifiAdapter, bool IsConnected, string? InterfaceName, string? AdapterDescription, string? Ssid, string? Band, int? Channel, double? ReceiveMbps, double? TransmitMbps, int? SignalPercent, int? RssiDbm, bool IsLikelyUsbAdapter, bool? UsbSelectiveSuspendEnabled)`
  - `WifiDiagnosticsService.ParseNetshInterfaces(string output) -> WifiStatus`
  - `WifiDiagnosticsService.ParseUsbSuspendActive(string powercfgOutput) -> bool?`
  - `WifiDiagnosticsService.GetCurrentStatusAsync(CancellationToken ct) -> WifiStatus`
  - `WifiDiagnosticsService.SetUsbSelectiveSuspendAsync(bool enabled, CancellationToken ct) -> bool`

- [ ] **Step 1: Escrever testes unitários que falham em `WifiDiagnosticsServiceTests.cs`**
  - `ParseNetshInterfaces_EnglishOutput_ExtractsSsidChannelRatesAndSignal` *(Review Focus #4)* — fixture real do `TP-Link_89FF_5G` (Canal 48, 433.3 Mbps, 94%, -52 dBm, `IsLikelyUsbAdapter = true`).
  - `ParseNetshInterfaces_PortugueseOutput_ExtractsSsidChannelRatesAndSignal` *(Review Focus #4)* — fixture PT-PT/PT-BR (`Sinal`, `Canal`, `Taxa de receção`, `Banda`).
  - `ParseNetshInterfaces_NoWirelessInterface_ReturnsHasWifiFalse` *(Review Focus #1)* — fixture "There is no wireless interface on the system" / vazio.
  - `ParseUsbSuspendActive_HexOneAndHexZero_ParsesCorrectly` — verifica `0x00000001 -> true` e `0x00000000 -> false`.

- [ ] **Step 2: Correr testes para confirmar falha**
  Run: `dotnet test --filter WifiDiagnosticsServiceTests`
  Expected: FAIL.

- [ ] **Step 3: Implementar `WifiDiagnosticsService.cs`**
  Parser resiliente por lista de chaves EN/PT, deteção de adaptador USB via `AdapterDescription` (`USB`) e PnP `USB\VID_...`, e leitura/escrita da Suspensão Seletiva USB no `SCHEME_CURRENT` via `powercfg /q` e `powercfg /setacvalueindex` + `/setdcvalueindex` + `/setactive`.

- [ ] **Step 4: Correr testes para confirmar sucesso**
  Run: `dotnet test --filter WifiDiagnosticsServiceTests`
  Expected: PASS (4/4).

- [ ] **Step 5: Commit**
  ```bash
  git add optimizerDuck/SudModules/Network/Services/WifiDiagnosticsService.cs optimizerDuck.Test/SudModules/Network/WifiDiagnosticsServiceTests.cs
  git commit -m "feat(network): add multi-locale Wi-Fi diagnostics and USB selective suspend control"
  ```

---

### Task 5: Scan LAN Seguro e Fingerprint Passivo do Router (`LanScannerService`)

**Files:**
- Create: `optimizerDuck/SudModules/Network/Services/LanScannerService.cs`
- Test: `optimizerDuck.Test/SudModules/Network/LanScannerServiceTests.cs`

**Interfaces:**
- Consumes: `NetworkModels.cs`.
- Produces:
  - `record LanDevice(string IpAddress, string MacAddress, string Vendor, int? RttMs, bool IsGateway, bool IsLocalMachine)`
  - `record RouterFingerprint(string GatewayIp, string? DetectedVendor, string? ModelHint, bool HttpReachable)`
  - `LanScannerService.EnumerateSafeSlash24Targets(string localIp, string subnetMask) -> IReadOnlyList<string>`
  - `LanScannerService.ParseArpTable(string arpOutput, string? gatewayIp, string? localIp) -> IReadOnlyList<LanDevice>`
  - `LanScannerService.LookupVendor(string mac) -> string`
  - `LanScannerService.ScanLanAsync(string localIp, string subnetMask, string? gatewayIp, CancellationToken ct) -> IReadOnlyList<LanDevice>`
  - `LanScannerService.FingerprintRouterAsync(string gatewayIp, CancellationToken ct) -> RouterFingerprint`

- [ ] **Step 1: Escrever testes unitários que falham em `LanScannerServiceTests.cs`**
  - `EnumerateSafeSlash24Targets_ValidPrivate24_Returns254Hosts`
  - `EnumerateSafeSlash24Targets_Slash16OrLoopback_CapsOrReturnsEmpty` *(Review Focus #5)* — `127.0.0.1` devolve vazio; `10.0.5.12 / 255.255.0.0` limita-se ao `/24` local (`10.0.5.1..254`, max 254).
  - `ParseArpTable_FiltersMulticastAndBroadcast_AndResolvesVendors` *(Review Focus #4)* — ignora `224.x`, `239.x`, `255.x` e identifica `a8-29-48-...` como `TP-Link`, `a8-9c-ed-...` como `Xiaomi`.
  - `FingerprintRouterAsync_UnreachableOrTimeout_ReturnsGracefulUnknown` *(Review Focus #2)* — com `HttpMessageHandler` mock a lançar `TaskCanceledException`, devolve `HttpReachable = false`, `DetectedVendor = null` sem exceção.

- [ ] **Step 2: Correr testes para confirmar falha**
  Run: `dotnet test --filter LanScannerServiceTests`
  Expected: FAIL.

- [ ] **Step 3: Implementar `LanScannerService.cs`**
  Implementar ping sweep paralelo com `SemaphoreSlim(32)` + timeout 500 ms + `CancellationToken`, parser ARP multi-idioma, tabela OUI compacta dos 40 fabricantes mais comuns (TP-Link, ASUS, Xiaomi, Apple, Samsung, Intel, Realtek, MEO/Altice, NOS, Vodafone, Huawei, etc.) e cliente HTTP com `AllowAutoRedirect = false` e timeout 2 s (somente leitura passiva de header `Server` / `<title>` / `<meta name="version">`).

- [ ] **Step 4: Correr testes para confirmar sucesso**
  Run: `dotnet test --filter LanScannerServiceTests`
  Expected: PASS (4/4).

- [ ] **Step 5: Commit**
  ```bash
  git add optimizerDuck/SudModules/Network/Services/LanScannerService.cs optimizerDuck.Test/SudModules/Network/LanScannerServiceTests.cs
  git commit -m "feat(network): add safe /24 LAN scanner and passive router fingerprinting"
  ```

---

### Task 6: Interface WPF `Rede & Router` e Integração na Navegação

**Files:**
- Create: `optimizerDuck/SudModules/Network/ViewModels/NetworkPageViewModel.cs`
- Create: `optimizerDuck/SudModules/Network/Views/NetworkPage.xaml`
- Create: `optimizerDuck/SudModules/Network/Views/NetworkPage.xaml.cs`
- Modify: `optimizerDuck/App.xaml.cs`
- Modify: `optimizerDuck/UI/Windows/MainWindow.xaml` (e code-behind se necessário)

**Interfaces:**
- Consumes: `DoubleNatAnalyzer`, `DnsBenchmarkService`, `WifiDiagnosticsService`, `LanScannerService`.
- Produces: página navegável **Rede & Router** no menu lateral do `SUD Optimizer`, com atualização assíncrona sem bloquear a UI.

- [ ] **Step 1: Implementar `NetworkPageViewModel.cs`**
  Expor propriedades observáveis (`WifiStatus`, `DoubleNatReport`, `RouterFingerprint`, `DnsResults`, `LanDevices`, `IsScanning`, `StatusMessage`) e `AsyncRelayCommand`s:
  - `RunFullScanCommand` (executa Wi-Fi + Duplo NAT + DNS benchmark + Router fingerprint + LAN scan em paralelo com `CancellationToken`)
  - `ApplyDnsCommand(DnsProviderPreset)` + `RevertDnsCommand`
  - `ToggleUsbSelectiveSuspendCommand`

- [ ] **Step 2: Implementar `NetworkPage.xaml` e `NetworkPage.xaml.cs` em WPF UI (Fluent/Mica)**
  Layout de cartões coerente com o `optimizerDuck`:
  1. Cartão **Estado Wi-Fi & USB** (SSID, 5 GHz/Canal, Sinal %, Link Mbps, badge USB + interruptor Suspensão Seletiva USB)
  2. Cartão **Rota & Duplo NAT** (salto 1 → salto 2, badge Verde *Direto* / Amarelo *Duplo NAT*, dica para Modo AP)
  3. Cartão **Benchmark & Troca de DNS** (tabela Atual vs Cloudflare vs Google vs Quad9 + botões 1-clique *Aplicar* e *Reverter*)
  4. Cartão **Dispositivos na Rede Local (LAN)** (tabela IP, MAC, Fabricante, RTT, papel Router/Este PC)

- [ ] **Step 3: Registar DI em `App.xaml.cs` e adicionar entrada na barra lateral em `MainWindow.xaml`**
  Registar os 4 serviços + `NetworkPageViewModel` + `NetworkPage` como singletons e ligar o item de navegação **Rede & Router** (ícone `Wifi124` / `Globe24`).

- [ ] **Step 4: Compilar, correr toda a suite de testes e testar arranque real da app**
  Run: `dotnet test`
  Expected: 100% PASS.
  Run: `dotnet build optimizerDuck/optimizerDuck.csproj -c Release`
  Expected: Build succeeded com 0 erros e executável gerado com ícone SW.

- [ ] **Step 5: Commit final da Fase 0 + Fase 1**
  ```bash
  git add optimizerDuck/SudModules/Network/ optimizerDuck/App.xaml.cs optimizerDuck/UI/
  git commit -m "feat(ui): integrate Rede & Router page in SUD Optimizer navigation"
  ```
