# SUD Optimizer — Plano de Implementação (Fase 2: NVIDIA & GPU Pro)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Implementar o módulo completo **NVIDIA & GPU Pro** em `optimizerDuck/SudModules/Nvidia/` (Raio-X em tempo real via `nvidia-smi -q -x` + HAGS/Motherboard, Perfis Inteligentes por Jogo via `NVDRS` nativo, Assistente G-Sync/High-Hz reversível, e Limpeza Segura de Shader Cache integrada também na *Limpeza de Disco*), com cobertura xUnit completa e degradação graciosa em sistemas sem GPU NVIDIA.

**Architecture:** Todo o código novo fica isolado em `optimizerDuck/SudModules/Nvidia/` (`Models/`, `Services/`, `ViewModels/`, `Views/`) e `optimizerDuck.Test/SudModules/Nvidia/`, com pontos de ligação mínimos no núcleo (`ApplicationServiceCollectionExtensions.cs`, `MainWindow.xaml`, `CleanupItem.cs`, `DiskCleanupService.cs`). A interoperabilidade com `nvapi64.dll` fica encapsulada atrás de `INvApiDrsClient`, permitindo testar 100% da lógica de perfis, G-Sync e baseline de undo sem driver NVIDIA em CI, mantendo validação real quando `nvapi64.dll` e `nvidia-smi.exe` estão presentes.

**Tech Stack:** C# 13 / .NET 10 (`net10.0-windows`, `AllowUnsafeBlocks=true`), WPF, WPF-UI 4.3.0, CommunityToolkit.Mvvm, Win32 (`EnumDisplaySettingsW`, `NativeLibrary`), `nvidia-smi -q -x`, xUnit v3 + Microsoft.Testing.Platform.

**Spec:** [2026-12-19-sud-optimizer-design.md](../specs/2026-12-19-sud-optimizer-design.md)

---

## Global Constraints

- **Isolamento upstream:** todo o código novo vive em `optimizerDuck/SudModules/Nvidia/`; alterações no núcleo limitam-se a DI (`ApplicationServiceCollectionExtensions.cs`), entrada de navegação (`MainWindow.xaml`) e suporte a itens de Shader Cache na *Limpeza de Disco* (`CleanupItem.cs`, `DiskCleanupService.cs`).
- **Zero novas dependências NuGet:** usar apenas BCL/.NET 10, `NativeLibrary` para `nvapi64.dll`, `ProcessRunner` / `Process` para `nvidia-smi -q -x` e P/Invoke Win32 (`user32.dll` `EnumDisplaySettingsW`).
- **Regra anti-meta de energia GPU:** o perfil global NVIDIA **nunca** é colocado em `Preferir desempenho máximo` (permanece em `Normal` / `Optimal Power` para evitar GPU a 55 °C em `P0` em repouso); apenas executáveis de jogos leves DX11/eSports selecionados recebem `Preferir desempenho máximo`.
- **Reversão garantida:** toda escrita NVDRS persiste primeiro o estado anterior (*first-write-wins baseline*) em `%LocalAppData%\optimizerDuck\Revert\sud-nvidia-undo.json`, diferenciando definições previamente ausentes (restaura default) de definições personalizadas (restaura `uint` anterior).
- **Localização intacta:** não adicionar chaves órfãs em `Translations.resx` sem atualizar todos os 20 satélites; `LanguageManagerTests.EveryNeutralKey_ResolvesInEverySupportedLanguage` e `OptimizationValidationTests` têm de continuar 100% verdes.
- **Compilação estrita:** `TreatWarningsAsErrors=true` e `EnforceCodeStyleInBuild=true` em ambos os projetos (quatro espaços, LF, namespaces file-scoped, `CancellationToken` como último parâmetro em métodos `*Async`).

## Review Focus

1. **PC sem GPU NVIDIA (AMD/Intel) ou driver sem `nvidia-smi.exe` / `nvapi64.dll`:** `NvidiaTelemetryService` e `NvApiDrsNativeClient` nunca lançam `DllNotFoundException`/`Win32Exception`; devolvem `NvidiaAvailability.NoNvidiaGpu` ou `DriverToolsUnavailable` e a página exibe painel informativo limpo com ações desativadas *(testado em Task 1, Task 2 e Task 6)*.
2. **Saída real moderna de `nvidia-smi -q -x` com temperatura decimal (`37.45 C`), consumo `[N/A]`, `<kmd_version>` e largura `8x`:** `NvidiaTelemetryService.ParseNvidiaSmiXml` usa `CultureInfo.InvariantCulture`, tolera `[N/A]`/`N/A` em qualquer métrica opcional e suporta `<gpu_power_readings>` e `<power_readings>` legado *(testado em Task 1)*.
3. **Reversão NVDRS quando a definição não existia antes vs quando já tinha valor personalizado (e múltiplos cliques em Aplicar):** `NvidiaProfileService` e `GsyncWizardService` preservam o primeiro baseline gravado em disco e chamam `RestoreGlobalSettingDefault` quando `Existed == false` ou `WriteGlobalDwordSetting` com o valor exato anterior quando `Existed == true` *(testado em Task 3 e Task 4)*.
4. **Monitor de 60 Hz, taxa inválida (`0 Hz` / RDP) ou High-Hz (`144/165/240/360 Hz`):** `GsyncWizardService.BuildPresetPlan` rejeita taxas `<= 0` sem gravar limite inválido, aplica `Hz - 4` limitado a `[20, 1000]` para monitores High-Hz e sinaliza aviso informativo quando `RefreshRateHz <= 60` *(testado em Task 4)*.
5. **Ficheiros de Shader Cache bloqueados por apps em execução ou junctions/symlinks em `%LocalAppData%\NVIDIA\DXCache`:** `NvidiaShaderCacheService` reutiliza `DiskCleanupTree.Process` (que rejeita reparse points e valida handles) e contabiliza ficheiros bloqueados separadamente sem falhar a limpeza dos restantes *(testado em Task 5)*.

---

## File Structure

### Criados (`optimizerDuck/SudModules/Nvidia/` + `optimizerDuck.Test/SudModules/Nvidia/`)
- `optimizerDuck/SudModules/Nvidia/Models/NvidiaModels.cs` — records e enums imutáveis do domínio NVIDIA (telemetria, ReBAR, perfis de jogo, plano G-Sync, estado de undo, alvos de shader cache).
- `optimizerDuck/SudModules/Nvidia/Services/NvidiaTelemetryService.cs` — parser XML `nvidia-smi -q -x`, deteção de Resizable BAR (`BAR1`), leitura de HAGS (`HwSchMode`), dicas contextuais por motherboard/P-State e captura assíncrona resiliente.
- `optimizerDuck/SudModules/Nvidia/Services/INvApiDrsClient.cs` — contrato testável para leitura/escrita/restauro de definições globais e perfis de aplicação NVDRS.
- `optimizerDuck/SudModules/Nvidia/Services/NvApiDrsConstants.cs` — IDs oficiais NVAPI (`nvapi_QueryInterface`, setting IDs e valores DWORD verificados contra `NvApiDriverSettings.h`).
- `optimizerDuck/SudModules/Nvidia/Services/NvApiDrsNativeClient.cs` — implementação P/Invoke segura sobre `nvapi64.dll` via `NativeLibrary.TryLoad` com structs de tamanho validado (`NVDRS_SETTING_V1` = 12320 B, `NVDRS_PROFILE_V1` = 4116 B, `NVDRS_APPLICATION_V1` = 12296 B).
- `optimizerDuck/SudModules/Nvidia/Services/NvidiaUndoStore.cs` — leitura/escrita atómica *first-write-wins* de `%LocalAppData%\optimizerDuck\Revert\sud-nvidia-undo.json`.
- `optimizerDuck/SudModules/Nvidia/Services/NvidiaProfileService.cs` — catálogo de jogos leves DX11/eSports, descoberta automática de instalações (Steam `libraryfolders.vdf`, Riot `RiotClientInstalls.json`, pastas padrão), aplicação por jogo com perfil global em `Normal` e reversão.
- `optimizerDuck/SudModules/Nvidia/Services/GsyncWizardService.cs` — leitura de `CurrentRefreshRate` via `EnumDisplaySettingsW`, cálculo `Hz − 4`, leitura/aplicação/reversão atómica do preset G-Sync completo via NVDRS.
- `optimizerDuck/SudModules/Nvidia/Services/NvidiaShaderCacheService.cs` — scan e limpeza segura de `NVIDIA DXCache`, `NVIDIA GLCache` e `DirectX D3DSCache` reutilizando `DiskCleanupTree.Process`.
- `optimizerDuck/SudModules/Nvidia/ViewModels/NvidiaPageViewModel.cs` — ViewModel (`ViewModel`, `IDisposable`) assíncrono com estado de Raio-X, G-Sync, Perfis por Jogo e Shader Cache.
- `optimizerDuck/SudModules/Nvidia/Views/NvidiaPage.xaml` (+ `.xaml.cs`) — página Fluent/WPF-UI coerente com `NetworkPage.xaml`.
- `optimizerDuck.Test/SudModules/Nvidia/NvidiaTelemetryServiceTests.cs`
- `optimizerDuck.Test/SudModules/Nvidia/NvApiDrsNativeTests.cs`
- `optimizerDuck.Test/SudModules/Nvidia/NvidiaProfileServiceTests.cs`
- `optimizerDuck.Test/SudModules/Nvidia/GsyncWizardServiceTests.cs`
- `optimizerDuck.Test/SudModules/Nvidia/NvidiaShaderCacheServiceTests.cs`
- `optimizerDuck.Test/SudModules/Nvidia/NvidiaPageViewModelTests.cs`

### Modificados (pontos mínimos no núcleo)
- `optimizerDuck/Domain/Optimizations/Models/Cleanup/CleanupItem.cs` — propriedades opcionais `FallbackName` / `FallbackDescription` usadas quando `NameKey`/`DescriptionKey` estiverem vazias.
- `optimizerDuck/Services/UI/DiskCleanupService.cs` — expõe os 3 alvos de Shader Cache de `NvidiaShaderCacheService` em `GetCleanupItems()` (apenas quando existentes ou sempre listados com 0 B seguros, tal como `OldWindowsInstallation`).
- `optimizerDuck/ApplicationServiceCollectionExtensions.cs` — registo DI singleton dos serviços, ViewModel e `NvidiaPage`.
- `optimizerDuck/UI/Windows/MainWindow.xaml` — entrada de navegação **NVIDIA & GPU Pro** logo abaixo de **Rede & Router**.

---

### Task 1: Modelos NVIDIA e Raio-X em Tempo Real (`NvidiaTelemetryService`)

**Files:**
- Create: `optimizerDuck/SudModules/Nvidia/Models/NvidiaModels.cs`
- Create: `optimizerDuck/SudModules/Nvidia/Services/NvidiaTelemetryService.cs`
- Test: `optimizerDuck.Test/SudModules/Nvidia/NvidiaTelemetryServiceTests.cs`

**Interfaces:**
- Consumes: `optimizerDuck.Services.System.SystemInfo`, `optimizerDuck.Services.System.GpuVendor`.
- Produces:
  - `enum NvidiaAvailability { Available, NoNvidiaGpu, DriverToolsUnavailable }`
  - `enum ResizableBarStatus { Unknown, Active, Inactive }`
  - `enum NvDrsPowerMode { Unknown, Normal, PreferMaxPerformance, Adaptive }`
  - `enum NvDrsShaderCachePreset { DriverDefault, Size10Gb, Unlimited }`
  - `record NvidiaGpuTelemetry(string Name, string? DriverVersion, string? PState, double? TemperatureC, int? GraphicsClockMhz, int? MemoryClockMhz, int? VramTotalMiB, int? VramUsedMiB, int? Bar1TotalMiB, int? Bar1UsedMiB, int? PcieCurrentGen, int? PcieMaxGen, int? PcieCurrentWidth, int? PcieMaxWidth, double? PowerDrawWatts, double? PowerLimitWatts, ResizableBarStatus ResizableBar)`
  - `record NvidiaDiagnosticSnapshot(NvidiaAvailability Availability, IReadOnlyList<NvidiaGpuTelemetry> Gpus, bool? HagsEnabled, string? MotherboardName, string? MotherboardHint, string? DiagnosticNote)`
  - `NvidiaTelemetryService.ParseNvidiaSmiXml(string xml) -> IReadOnlyList<NvidiaGpuTelemetry>`
  - `NvidiaTelemetryService.EvaluateResizableBar(int? bar1TotalMiB, int? vramTotalMiB) -> ResizableBarStatus`
  - `NvidiaTelemetryService.ReadHagsEnabled(Func<string, string, object?> readRegistryValue) -> bool?`
  - `NvidiaTelemetryService.BuildMotherboardHint(string? motherboardName, ResizableBarStatus rebarStatus, string? pstate, double? temperatureC) -> string?`
  - `NvidiaTelemetryService.CaptureSnapshotAsync(SystemInfo? systemInfo, CancellationToken cancellationToken = default) -> Task<NvidiaDiagnosticSnapshot>`

- [ ] **Step 1: Escrever testes unitários que falham em `NvidiaTelemetryServiceTests.cs`**

```csharp
namespace optimizerDuck.Test.SudModules.Nvidia;

public sealed class NvidiaTelemetryServiceTests
{
    [Fact]
    public void ParseNvidiaSmiXml_ModernDriverWithDecimalTempAndNaPower_ExtractsAllMetricsAndActiveReBar()
    {
        const string xml = """
            <nvidia_smi_log>
              <driver_version>621.01</driver_version>
              <kmd_version>621.01</kmd_version>
              <gpu id="00000000:01:00.0">
                <product_name>NVIDIA GeForce RTX 4060</product_name>
                <performance_state>P8</performance_state>
                <fb_memory_usage>
                  <total>8188 MiB</total>
                  <used>997 MiB</used>
                </fb_memory_usage>
                <bar1_memory_usage>
                  <total>8192 MiB</total>
                  <used>8163 MiB</used>
                </bar1_memory_usage>
                <temperature>
                  <gpu_temp>37.45 C</gpu_temp>
                </temperature>
                <clocks>
                  <graphics_clock>210 MHz</graphics_clock>
                  <mem_clock>405 MHz</mem_clock>
                </clocks>
                <pci>
                  <pci_gpu_link_info>
                    <pcie_gen>
                      <current_link_gen>1</current_link_gen>
                      <max_link_gen>3</max_link_gen>
                    </pcie_gen>
                    <link_widths>
                      <current_link_width>8x</current_link_width>
                      <max_link_width>8x</max_link_width>
                    </link_widths>
                  </pci_gpu_link_info>
                </pci>
                <gpu_power_readings>
                  <power_draw>N/A</power_draw>
                  <current_power_limit>115.00 W</current_power_limit>
                </gpu_power_readings>
              </gpu>
            </nvidia_smi_log>
            """;

        var gpus = NvidiaTelemetryService.ParseNvidiaSmiXml(xml);

        var gpu = Assert.Single(gpus);
        Assert.Equal("NVIDIA GeForce RTX 4060", gpu.Name);
        Assert.Equal("621.01", gpu.DriverVersion);
        Assert.Equal("P8", gpu.PState);
        Assert.Equal(37.45, gpu.TemperatureC);
        Assert.Equal(210, gpu.GraphicsClockMhz);
        Assert.Equal(405, gpu.MemoryClockMhz);
        Assert.Equal(8188, gpu.VramTotalMiB);
        Assert.Equal(8192, gpu.Bar1TotalMiB);
        Assert.Equal(1, gpu.PcieCurrentGen);
        Assert.Equal(3, gpu.PcieMaxGen);
        Assert.Equal(8, gpu.PcieCurrentWidth);
        Assert.Equal(8, gpu.PcieMaxWidth);
        Assert.Null(gpu.PowerDrawWatts);
        Assert.Equal(115.0, gpu.PowerLimitWatts);
        Assert.Equal(ResizableBarStatus.Active, gpu.ResizableBar);
    }

    [Fact]
    public void ParseNvidiaSmiXml_LegacyPowerReadingsAnd256MiBBar1_DetectsInactiveReBar()
    {
        // Fixture with <power_readings><power_draw>18.50 W</power_draw><power_limit>170.00 W</power_limit></power_readings>
        // and <bar1_memory_usage><total>256 MiB</total></bar1_memory_usage> on 8192 MiB VRAM
        // Asserts PowerDrawWatts == 18.5, PowerLimitWatts == 170.0, ResizableBar == ResizableBarStatus.Inactive
    }

    [Fact]
    public void BuildMotherboardHint_AsusB460WithInactiveReBar_MentionsSrIovConflict()
    {
        var hint = NvidiaTelemetryService.BuildMotherboardHint(
            "PRIME B460M-A",
            ResizableBarStatus.Inactive,
            "P8",
            36.0
        );

        Assert.NotNull(hint);
        Assert.Contains("SR-IOV", hint, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Above 4G", hint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildMotherboardHint_IdleStuckInP0AndWarm_WarnsAboutGlobalPowerMode()
    {
        var hint = NvidiaTelemetryService.BuildMotherboardHint(
            "MSI MAG B550 TOMAHAWK",
            ResizableBarStatus.Active,
            "P0",
            56.0
        );

        Assert.NotNull(hint);
        Assert.Contains("P0", hint);
        Assert.Contains("Normal", hint);
    }

    [Fact]
    public void ReadHagsEnabled_MapsRegistryValues_2True_1False_NullUnknown()
    {
        Assert.True(NvidiaTelemetryService.ReadHagsEnabled((_, _) => 2));
        Assert.False(NvidiaTelemetryService.ReadHagsEnabled((_, _) => 1));
        Assert.Null(NvidiaTelemetryService.ReadHagsEnabled((_, _) => null));
    }

    [Fact]
    public async Task CaptureSnapshotAsync_WhenOnlyAmdGpuInSystemInfo_ReturnsNoNvidiaGpuWithoutRunningSmi()
    {
        // Review Focus #1: SystemInfo with single GpuVendor.Amd returns NvidiaAvailability.NoNvidiaGpu
        // and never invokes the process runner delegate.
    }
}
```

- [ ] **Step 2: Correr testes para confirmar falha**

Run: `dotnet test optimizerDuck.slnx -c Release --filter-class "*NvidiaTelemetryServiceTests*"`
Expected: FAIL (compilação falha porque tipos ainda não existem).

- [ ] **Step 3: Implementar `NvidiaModels.cs` e `NvidiaTelemetryService.cs`**

- Em `NvidiaModels.cs`, definir todos os records/enums de domínio NVIDIA necessários às Tasks 1–6 (mantendo o ficheiro focado em DTOs imutáveis sem lógica de I/O).
- Em `NvidiaTelemetryService.cs`:
  - `ParseNvidiaSmiXml(string xml)`: usar `XDocument.Parse` com fallback seguro em XML vazio/inválido; ler `<kmd_version>` depois `<driver_version>`; extrair números iniciais com `CultureInfo.InvariantCulture` ignorando `[N/A]` / `N/A` / `[Not Supported]`; suportar `<gpu_power_readings>` (`current_power_limit` / `default_power_limit`) e `<power_readings>` (`power_limit`).
  - `EvaluateResizableBar(int? bar1TotalMiB, int? vramTotalMiB)`: `null` -> `Unknown`; `bar1TotalMiB >= 1024 || (vramTotalMiB > 0 && bar1TotalMiB >= vramTotalMiB / 2)` -> `Active`; caso contrário -> `Inactive`.
  - `BuildMotherboardHint(...)`: priorizar aviso `SR-IOV` + `Above 4G Decoding` + `Re-Size BAR Support` quando `rebarStatus == Inactive` e motherboard casa `H410|B460|H510|B560|ASUS`; fallback genérico de BIOS quando `Inactive`; se `rebarStatus == Active` e `pstate == "P0"` com `temperatureC >= 50.0`, avisar sobre perfil global preso em *Preferir desempenho máximo* e sugerir manter `Normal` + perfis por jogo.
  - `CaptureSnapshotAsync`: injetar opcionalmente `Func<CancellationToken, Task<string?>>? runSmiXml` (construtor `internal`) para testes determinísticos; em produção procura `nvidia-smi.exe` em `%SystemRoot%\System32\nvidia-smi.exe` e `%ProgramFiles%\NVIDIA Corporation\NVSMI\nvidia-smi.exe` com timeout 5 s.

- [ ] **Step 4: Compilar e correr testes**

Run: `dotnet build optimizerDuck.slnx -c Release --no-restore; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet test optimizerDuck.slnx --no-build -c Release --filter-class "*NvidiaTelemetryServiceTests*"`
Expected: PASS (6/6).

- [ ] **Step 5: Commit**

```powershell
git add optimizerDuck/SudModules/Nvidia/Models/NvidiaModels.cs optimizerDuck/SudModules/Nvidia/Services/NvidiaTelemetryService.cs optimizerDuck.Test/SudModules/Nvidia/NvidiaTelemetryServiceTests.cs
git commit -m "feat(nvidia): add real-time nvidia-smi XML telemetry, ReBAR, HAGS and motherboard diagnostics"
```

---

### Task 2: Camada Nativa `NVDRS` (`INvApiDrsClient`, `NvApiDrsConstants`, `NvApiDrsNativeClient`)

**Files:**
- Create: `optimizerDuck/SudModules/Nvidia/Services/INvApiDrsClient.cs`
- Create: `optimizerDuck/SudModules/Nvidia/Services/NvApiDrsConstants.cs`
- Create: `optimizerDuck/SudModules/Nvidia/Services/NvApiDrsNativeClient.cs`
- Test: `optimizerDuck.Test/SudModules/Nvidia/NvApiDrsNativeTests.cs`

**Interfaces:**
- Consumes: `NvidiaModels.cs`.
- Produces:
  - `record NvDrsDwordReadResult(bool Found, bool IsPredefined, uint Value)`
  - `record NvDrsAppMutationResult(bool Succeeded, bool ProfileCreated, bool ApplicationCreated, NvDrsDwordReadResult PreviousPowerSetting, string? ErrorMessage)`
  - `interface INvApiDrsClient`:
    - `bool IsAvailable { get; }`
    - `NvDrsDwordReadResult ReadGlobalDwordSetting(uint settingId)`
    - `bool WriteGlobalDwordSettings(IReadOnlyDictionary<uint, uint> settings, out string? error)`
    - `bool RestoreGlobalSettingsDefault(IReadOnlyCollection<uint> settingIds, out string? error)`
    - `NvDrsDwordReadResult ReadAppDwordSetting(string profileName, string executableName, uint settingId)`
    - `NvDrsAppMutationResult ApplyAppDwordSetting(string profileName, string executableName, string friendlyName, uint settingId, uint value)`
    - `bool RevertAppDwordSetting(string profileName, string executableName, uint settingId, NvDrsDwordReadResult previousSetting, out string? error)`
  - `NvApiDrsConstants`:
    - Setting IDs verificados:
      - `PreferredPstateId = 0x1057EB71u` (`PreferredPstateOptimalPower = 0x00000005u`, `PreferredPstatePreferMax = 0x00000001u`, `PreferredPstateAdaptive = 0x00000000u`)
      - `VSyncModeId = 0x00A879CFu` (`VSyncForceOn = 0x47814940u`, `VSyncForceOff = 0x08416747u`, `VSyncUse3DApp = 0x60925292u`)
      - `FrameRateLimiterV3Id = 0x10835002u`
      - `BackgroundAppMaxFpsId = 0x10835016u`
      - `ShaderDiskCacheMaxSizeId = 0x00AC8497u` (`ShaderCacheDriverDefault = 0u`, `ShaderCache10GbMb = 10240u`, `ShaderCacheUnlimited = 0xFFFFFFFFu`)
    - `NvApiDrsNativeClient.SettingStructSize == 12320`, `ProfileStructSize == 4116`, `ApplicationStructSize == 12296`, `MakeVersion(int size, int version) -> uint`.

- [ ] **Step 1: Escrever testes unitários que falham em `NvApiDrsNativeTests.cs`**

```csharp
namespace optimizerDuck.Test.SudModules.Nvidia;

public sealed class NvApiDrsNativeTests
{
    [Fact]
    public void NativeStructLayouts_MatchOfficialNvApiAbiSizesAndVersions()
    {
        Assert.Equal(12320, NvApiDrsNativeClient.SettingStructSize);
        Assert.Equal(4116, NvApiDrsNativeClient.ProfileStructSize);
        Assert.Equal(12296, NvApiDrsNativeClient.ApplicationStructSize);
        Assert.Equal(0x00013020u, NvApiDrsNativeClient.SettingStructVersion);
        Assert.Equal(0x00011014u, NvApiDrsNativeClient.ProfileStructVersion);
        Assert.Equal(0x00013008u, NvApiDrsNativeClient.ApplicationStructVersion);
    }

    [Fact]
    public void SettingConstants_MatchVerifiedNvApiDriverSettingsIds()
    {
        Assert.Equal(0x1057EB71u, NvApiDrsConstants.PreferredPstateId);
        Assert.Equal(0x00A879CFu, NvApiDrsConstants.VSyncModeId);
        Assert.Equal(0x10835002u, NvApiDrsConstants.FrameRateLimiterV3Id);
        Assert.Equal(0x10835016u, NvApiDrsConstants.BackgroundAppMaxFpsId);
        Assert.Equal(0x00AC8497u, NvApiDrsConstants.ShaderDiskCacheMaxSizeId);
        Assert.Equal(10240u, NvApiDrsConstants.ShaderCache10GbMb);
        Assert.Equal(0xFFFFFFFFu, NvApiDrsConstants.ShaderCacheUnlimited);
    }

    [Fact]
    public void MissingLibraryPath_ReturnsUnavailableWithoutThrowing()
    {
        // Review Focus #1: pointing client at nonexistent DLL path sets IsAvailable == false
        // and ReadGlobalDwordSetting returns Found=false without throwing DllNotFoundException.
        using var client = new NvApiDrsNativeClient("nonexistent_nvapi_test_999.dll");
        Assert.False(client.IsAvailable);
        var read = client.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId);
        Assert.False(read.Found);
        Assert.False(client.WriteGlobalDwordSettings(new Dictionary<uint, uint>(), out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void LiveReadOnlySmoke_WhenNvApiPresent_ReadsGlobalProfileWithoutError()
    {
        // Only executes assertions if nvapi64.dll is actually loaded on the host (skips cleanly on AMD/CI).
        using var client = new NvApiDrsNativeClient();
        if (!client.IsAvailable)
            Assert.Skip("nvapi64.dll not available on this host.");

        var result = client.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId);
        // Either Found (valid value) or not explicitly overridden — must never throw or corrupt memory.
        Assert.True(result.Found || result.Value == 0u);
    }
}
```

- [ ] **Step 2: Correr testes para confirmar falha**

Run: `dotnet test optimizerDuck.slnx -c Release --filter-class "*NvApiDrsNativeTests*"`
Expected: FAIL.

- [ ] **Step 3: Implementar `INvApiDrsClient.cs`, `NvApiDrsConstants.cs` e `NvApiDrsNativeClient.cs`**

- Usar `NativeLibrary.TryLoad(libraryName, out _handle)` + `NativeLibrary.TryGetExport(_handle, "nvapi_QueryInterface", out var queryPtr)` com `delegate* unmanaged[Cdecl]<uint, IntPtr>` (ou delegates geridos `UnmanagedFunctionPointer(CallingConvention.Cdecl)`).
- Declarar `NVDRS_SETTING_V1` com `[StructLayout(LayoutKind.Explicit, Size = 12320)]` (`version` @ 0, `settingName` @ 4, `settingId` @ 4100, `settingType` @ 4104, `settingLocation` @ 4108, `isCurrentPredefined` @ 4112, `isPredefinedValid` @ 4116, `u32PredefinedValue` @ 4120, `u32CurrentValue` @ 8220), `NVDRS_PROFILE_V1` (`Size = 4116`), e `NVDRS_APPLICATION_V1` (`Size = 12296`).
- Cada operação cria uma sessão DRS, chama `LoadSettings`, executa a leitura/escrita, chama `SaveSettings` em mutações e destrói a sessão num bloco `finally` sob um `Lock` interno (NVAPI DRS não é thread-safe entre chamadas concorrentes).
- Em `ApplyAppDwordSetting`: tentar `FindApplicationByName` primeiro (encontra perfil oficial NVIDIA existente para o jogo, ex: League of Legends / Valorant / CS2!), depois `FindProfileByName`, e só criar novo perfil + aplicação se nenhum existir; registar `PreviousPowerSetting` antes de escrever.

- [ ] **Step 4: Compilar e correr testes (incluindo o smoke read-only na RTX 4060 local)**

Run: `dotnet build optimizerDuck.slnx -c Release --no-restore; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet test optimizerDuck.slnx --no-build -c Release --filter-class "*NvApiDrsNativeTests*"`
Expected: PASS (4/4).

- [ ] **Step 5: Commit**

```powershell
git add optimizerDuck/SudModules/Nvidia/Services/INvApiDrsClient.cs optimizerDuck/SudModules/Nvidia/Services/NvApiDrsConstants.cs optimizerDuck/SudModules/Nvidia/Services/NvApiDrsNativeClient.cs optimizerDuck.Test/SudModules/Nvidia/NvApiDrsNativeTests.cs
git commit -m "feat(nvidia): add native NVAPI DRS client with verified ABI structs and read-only smoke test"
```

---

### Task 3: Perfis Inteligentes por Jogo & Persistência de Undo (`NvidiaUndoStore`, `NvidiaProfileService`)

**Files:**
- Create: `optimizerDuck/SudModules/Nvidia/Services/NvidiaUndoStore.cs`
- Create: `optimizerDuck/SudModules/Nvidia/Services/NvidiaProfileService.cs`
- Test: `optimizerDuck.Test/SudModules/Nvidia/NvidiaProfileServiceTests.cs`

**Interfaces:**
- Consumes: `NvidiaModels.cs`, `INvApiDrsClient`, `NvApiDrsConstants`, `optimizerDuck.Common.Helpers.Shared.RevertDirectory`.
- Produces:
  - `record NvDrsSettingBackup(bool Existed, uint Value)`
  - `record NvDrsGameProfileBackup(string ProfileName, string ExecutableName, NvDrsSettingBackup PreviousPowerSetting)`
  - `record NvidiaUndoState(Dictionary<uint, NvDrsSettingBackup> GlobalSettings, Dictionary<string, NvDrsGameProfileBackup> GameProfiles)`
  - `NvidiaUndoStore.DefaultStorePath` (`%LocalAppData%\optimizerDuck\Revert\sud-nvidia-undo.json`)
  - `NvidiaUndoStore.PersistGlobalBaseline(string path, uint settingId, NvDrsSettingBackup baseline)` (first-write-wins, escrita atómica via temp+replace)
  - `NvidiaUndoStore.PersistGameBaseline(string path, string gameKey, NvDrsGameProfileBackup baseline)`
  - `NvidiaUndoStore.Load(string path) -> NvidiaUndoState`
  - `NvidiaUndoStore.RemoveGlobalKeys(string path, IEnumerable<uint> settingIds)` / `RemoveGameKey(string path, string gameKey)`
  - `record KnownGameDefinition(string GameId, string DisplayName, string DefaultProfileName, string ExecutableName, IReadOnlyList<string> RelativeCandidatePaths)`
  - `record DetectedGameProfile(string GameId, string DisplayName, string ProfileName, string ExecutableName, string ExecutablePath, NvDrsPowerMode CurrentPowerMode, bool HasUndoBaseline)`
  - `NvidiaProfileService.ParseSteamLibraryPaths(string libraryFoldersVdfContent) -> IReadOnlyList<string>`
  - `NvidiaProfileService.DiscoverInstalledGames(IReadOnlyList<string> searchRoots) -> IReadOnlyList<DetectedGameProfile>`
  - `NvidiaProfileService.EnsureGlobalPowerNormal(string? undoStorePath = null) -> bool`
  - `NvidiaProfileService.ApplyGameMaxPerformance(DetectedGameProfile game, string? undoStorePath = null) -> bool`
  - `NvidiaProfileService.RevertGamePowerMode(string gameId, string? undoStorePath = null) -> bool`

- [ ] **Step 1: Escrever testes unitários que falham em `NvidiaProfileServiceTests.cs`**

```csharp
namespace optimizerDuck.Test.SudModules.Nvidia;

public sealed class NvidiaProfileServiceTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("sud-nvidia-profiles-");

    [Fact]
    public void ParseSteamLibraryPaths_ExtractsEscapedWindowsFoldersFromVdf()
    {
        const string vdf = """
            "libraryfolders"
            {
                "0" { "path" "C:\\Program Files (x86)\\Steam" }
                "1" { "path" "D:\\SteamLibrary" }
            }
            """;

        var paths = NvidiaProfileService.ParseSteamLibraryPaths(vdf);
        Assert.Equal([@"C:\Program Files (x86)\Steam", @"D:\SteamLibrary"], paths);
    }

    [Fact]
    public void DiscoverInstalledGames_FindsLeagueOfLegendsAndCs2Executables()
    {
        // Creates fake Riot Games\League of Legends\Game\League of Legends.exe
        // and steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe under _tempDir
        // Asserts both games are detected with exact ExecutableName ("Game\\League of Legends.exe" / "cs2.exe").
    }

    [Fact]
    public void ApplyGameMaxPerformance_KeepsGlobalNormalAndSetsGameToPreferMax()
    {
        // Uses fake INvApiDrsClient where global is initially PreferMax (0x1) and LoL has no override.
        // Calling ApplyGameMaxPerformance enforces global = OptimalPower (0x5),
        // writes LoL = PreferMax (0x1), and persists undo baseline.
    }

    [Fact]
    public void ApplyTwiceThenRevert_RestoresOriginalBaselineNotSecondValue()
    {
        // Review Focus #3: First apply captures Existed=false; second apply must NOT overwrite baseline with 0x1.
        // RevertGamePowerMode invokes RevertAppDwordSetting with previousSetting.Found == false (restores default)
        // and clears the game key from sud-nvidia-undo.json.
    }

    public void Dispose() => _tempDir.Delete(recursive: true);
}
```

- [ ] **Step 2: Correr testes para confirmar falha**

Run: `dotnet test optimizerDuck.slnx -c Release --filter-class "*NvidiaProfileServiceTests*"`
Expected: FAIL.

- [ ] **Step 3: Implementar `NvidiaUndoStore.cs` e `NvidiaProfileService.cs`**

- Catálogo `KnownGames` com jogos leves DX11 / eSports onde a NVIDIA cai frequentemente para `P5`:
  1. `LeagueOfLegends`: `Game\League of Legends.exe` (candidatos `Riot Games\League of Legends\Game\League of Legends.exe`)
  2. `Valorant`: `VALORANT-Win64-Shipping.exe` (`Riot Games\VALORANT\live\ShooterGame\Binaries\Win64\VALORANT-Win64-Shipping.exe`)
  3. `CounterStrike2`: `cs2.exe` (`steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe`)
  4. `Fortnite`: `FortniteClient-Win64-Shipping.exe` (`Epic Games\Fortnite\FortniteGame\Binaries\Win64\FortniteClient-Win64-Shipping.exe`)
  5. `RocketLeague`: `RocketLeague.exe` (`steamapps\common\rocketleague\Binaries\Win64\RocketLeague.exe`, `Epic Games\rocketleague\Binaries\Win64\RocketLeague.exe`)
  6. `ApexLegends`: `r5apex.exe` (`steamapps\common\Apex Legends\r5apex.exe`)
  7. `Overwatch2`: `Overwatch.exe` (`Overwatch\_retail_\Overwatch.exe`, `steamapps\common\Overwatch\Overwatch.exe`)
- `NvidiaUndoStore`: usar `Lock` estático + escrita atómica `File.WriteAllText(tmp)` + `File.Move(tmp, path, overwrite: true)` (mesmo padrão seguro de `DnsBenchmarkService`).
- `ApplyGameMaxPerformance`: garante que o global fica em `PreferredPstateOptimalPower` (`0x00000005u`) — gravando baseline global se ainda não existir — antes de aplicar `PreferredPstatePreferMax` (`0x00000001u`) ao perfil do jogo.
- Suportar também `CreateCustomGameProfile(string executableFullPath)` para permitir ao utilizador adicionar qualquer `.exe` manualmente na UI.

- [ ] **Step 4: Compilar e correr testes**

Run: `dotnet build optimizerDuck.slnx -c Release --no-restore; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet test optimizerDuck.slnx --no-build -c Release --filter-class "*NvidiaProfileServiceTests*"`
Expected: PASS (4/4).

- [ ] **Step 5: Commit**

```powershell
git add optimizerDuck/SudModules/Nvidia/Services/NvidiaUndoStore.cs optimizerDuck/SudModules/Nvidia/Services/NvidiaProfileService.cs optimizerDuck.Test/SudModules/Nvidia/NvidiaProfileServiceTests.cs
git commit -m "feat(nvidia): add per-game NVDRS power profiles with first-write-wins undo store"
```

---

### Task 4: Assistente G-Sync / Monitor High-Hz (`GsyncWizardService`)

**Files:**
- Create: `optimizerDuck/SudModules/Nvidia/Services/GsyncWizardService.cs`
- Test: `optimizerDuck.Test/SudModules/Nvidia/GsyncWizardServiceTests.cs`

**Interfaces:**
- Consumes: `NvidiaModels.cs`, `INvApiDrsClient`, `NvApiDrsConstants`, `NvidiaUndoStore`.
- Produces:
  - `record DisplayRefreshInfo(string DeviceName, int RefreshRateHz, bool IsPrimary)`
  - `record GsyncPresetPlan(int MonitorRefreshHz, int TargetMaxFps, int BackgroundMaxFps, NvDrsShaderCachePreset ShaderCachePreset, uint ShaderCacheSizeMb, bool IsHighRefreshMonitor, string? AdvisoryNote)`
  - `record GsyncPresetStatus(bool IsVSyncForcedOn, int? CurrentMaxFps, int? CurrentBackgroundMaxFps, uint? CurrentShaderCacheMb, NvDrsPowerMode GlobalPowerMode, bool HasUndoBaseline)`
  - `GsyncWizardService.GetPrimaryDisplayRefresh() -> DisplayRefreshInfo?` (via `EnumDisplaySettingsW(null, -1, ref devMode)`)
  - `GsyncWizardService.BuildPresetPlan(int monitorRefreshHz, NvDrsShaderCachePreset shaderCachePreset = NvDrsShaderCachePreset.Size10Gb) -> GsyncPresetPlan?`
  - `GsyncWizardService.ReadCurrentStatus(string? undoStorePath = null) -> GsyncPresetStatus`
  - `GsyncWizardService.ApplyPreset(GsyncPresetPlan plan, string? undoStorePath = null) -> (bool Succeeded, string? Error)`
  - `GsyncWizardService.RevertPreset(string? undoStorePath = null) -> (bool Succeeded, string? Error)`

- [ ] **Step 1: Escrever testes unitários que falham em `GsyncWizardServiceTests.cs`**

```csharp
namespace optimizerDuck.Test.SudModules.Nvidia;

public sealed class GsyncWizardServiceTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("sud-nvidia-gsync-");

    [Theory]
    [InlineData(144, 140, true)]
    [InlineData(165, 161, true)]
    [InlineData(240, 236, true)]
    [InlineData(360, 356, true)]
    [InlineData(60, 56, false)]
    public void BuildPresetPlan_ComputesRefreshMinus4AndFlagsHighHz(
        int refreshHz,
        int expectedMaxFps,
        bool expectedHighHz
    )
    {
        var plan = GsyncWizardService.BuildPresetPlan(refreshHz, NvDrsShaderCachePreset.Size10Gb);

        Assert.NotNull(plan);
        Assert.Equal(expectedMaxFps, plan.TargetMaxFps);
        Assert.Equal(30, plan.BackgroundMaxFps);
        Assert.Equal(10240u, plan.ShaderCacheSizeMb);
        Assert.Equal(expectedHighHz, plan.IsHighRefreshMonitor);
        if (!expectedHighHz)
            Assert.NotNull(plan.AdvisoryNote);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-60)]
    public void BuildPresetPlan_InvalidOrUnknownRefreshRate_ReturnsNull(int refreshHz)
    {
        // Review Focus #4
        Assert.Null(GsyncWizardService.BuildPresetPlan(refreshHz));
    }

    [Fact]
    public void ApplyPresetAndRevert_WritesAllFiveGlobalSettingsAndRestoresExactBaseline()
    {
        // Review Focus #3:
        // Fake INvApiDrsClient starts with VSync=Use3DApp (Found=true), MaxFps not found (Found=false),
        // BackgroundFps not found (Found=false), ShaderCache=4096 (Found=true), PowerMode=PreferMax (Found=true).
        // ApplyPreset(144 Hz, Unlimited) writes:
        //   VSyncModeId = VSyncForceOn (0x47814940)
        //   FrameRateLimiterV3Id = 140
        //   BackgroundAppMaxFpsId = 30
        //   ShaderDiskCacheMaxSizeId = 0xFFFFFFFF
        //   PreferredPstateId = OptimalPower (0x00000005)
        // RevertPreset restores VSync=Use3DApp, ShaderCache=4096, PowerMode=PreferMax,
        // and calls RestoreGlobalSettingsDefault for MaxFps & BackgroundFps, then removes those keys from undo JSON.
    }

    public void Dispose() => _tempDir.Delete(recursive: true);
}
```

- [ ] **Step 2: Correr testes para confirmar falha**

Run: `dotnet test optimizerDuck.slnx -c Release --filter-class "*GsyncWizardServiceTests*"`
Expected: FAIL.

- [ ] **Step 3: Implementar `GsyncWizardService.cs`**

- P/Invoke `[LibraryImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", StringMarshalling = StringMarshalling.Utf16)]` para ler `dmDisplayFrequency` do monitor principal (`ENUM_CURRENT_SETTINGS = -1`).
- Em `BuildPresetPlan`:
  - `if (monitorRefreshHz <= 0) return null;`
  - `targetMaxFps = Math.Clamp(monitorRefreshHz - 4, 20, 1000);`
  - `isHighHz = monitorRefreshHz >= 75;`
  - `advisoryNote = isHighHz ? null : "Monitor a 60 Hz ou inferior detetado: o limite Hz − 4 é recomendado sobretudo para monitores G-Sync/VRR High-Hz (≥75 Hz).";`
  - `shaderCacheSizeMb` mapeado de `DriverDefault -> 0u`, `Size10Gb -> 10240u`, `Unlimited -> 0xFFFFFFFFu`.
- Em `ApplyPreset`: lê os 5 IDs globais (`VSyncModeId`, `FrameRateLimiterV3Id`, `BackgroundAppMaxFpsId`, `ShaderDiskCacheMaxSizeId`, `PreferredPstateId`), persiste baseline via `NvidiaUndoStore.PersistGlobalBaseline` (first-write-wins), e chama `WriteGlobalDwordSettings`.
- Em `RevertPreset`: separa os 5 IDs em `toWrite` (`Existed == true`) e `toRestoreDefault` (`Existed == false`), aplica ambos e só remove os IDs do store se a operação NVDRS retornar `true`.

- [ ] **Step 4: Compilar e correr testes**

Run: `dotnet build optimizerDuck.slnx -c Release --no-restore; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet test optimizerDuck.slnx --no-build -c Release --filter-class "*GsyncWizardServiceTests*"`
Expected: PASS (all theories + revert test).

- [ ] **Step 5: Commit**

```powershell
git add optimizerDuck/SudModules/Nvidia/Services/GsyncWizardService.cs optimizerDuck.Test/SudModules/Nvidia/GsyncWizardServiceTests.cs
git commit -m "feat(nvidia): add G-Sync high-Hz wizard with Win32 refresh detection and atomic NVDRS undo"
```

---

### Task 5: Limpeza Segura de Shader Cache & Integração na *Limpeza de Disco*

**Files:**
- Create: `optimizerDuck/SudModules/Nvidia/Services/NvidiaShaderCacheService.cs`
- Modify: `optimizerDuck/Domain/Optimizations/Models/Cleanup/CleanupItem.cs:35-52`
- Modify: `optimizerDuck/Services/UI/DiskCleanupService.cs:39-116`
- Test: `optimizerDuck.Test/SudModules/Nvidia/NvidiaShaderCacheServiceTests.cs`

**Interfaces:**
- Consumes: `optimizerDuck.Services.UI.DiskCleanupTree.Process`, `CleanupItem`.
- Produces:
  - `record ShaderCacheTargetInfo(string Id, string DisplayName, string Description, string Path, long SizeBytes, long FileCount, bool Exists)`
  - `record ShaderCacheCleanResult(long FreedBytes, long DeletedFiles, int LockedOrSkippedFiles, bool Succeeded)`
  - `NvidiaShaderCacheService.GetDefaultTargetDescriptors(string? localAppData = null) -> IReadOnlyList<(string Id, string DisplayName, string Description, string Path)>`
    - `NvidiaDxCache`: `%LocalAppData%\NVIDIA\DXCache`
    - `NvidiaGlCache`: `%LocalAppData%\NVIDIA\GLCache`
    - `DirectXShaderCache`: `%LocalAppData%\D3DSCache`
  - `NvidiaShaderCacheService.ScanTargetsAsync(IReadOnlyList<(string Id, string DisplayName, string Description, string Path)> targets, CancellationToken cancellationToken = default) -> Task<IReadOnlyList<ShaderCacheTargetInfo>>`
  - `NvidiaShaderCacheService.CleanTargetsAsync(IReadOnlyList<(string Id, string DisplayName, string Description, string Path)> targets, CancellationToken cancellationToken = default) -> Task<ShaderCacheCleanResult>`
  - `CleanupItem.FallbackName` e `CleanupItem.FallbackDescription` (resolvidos quando `NameKey`/`DescriptionKey` são vazios, preservando 100% do comportamento de `Loc.Instance` para todos os itens existentes).

- [ ] **Step 1: Escrever testes unitários que falham em `NvidiaShaderCacheServiceTests.cs`**

```csharp
namespace optimizerDuck.Test.SudModules.Nvidia;

public sealed class NvidiaShaderCacheServiceTests : IDisposable
{
    private readonly DirectoryInfo _tempDir = Directory.CreateTempSubdirectory("sud-shader-cache-");

    [Fact]
    public void GetDefaultTargetDescriptors_ReturnsNvidiaDxGlAndDirectXPaths()
    {
        var targets = NvidiaShaderCacheService.GetDefaultTargetDescriptors(_tempDir.FullName);

        Assert.Equal(3, targets.Count);
        Assert.Contains(targets, t => t.Id == "NvidiaDxCache" && t.Path.EndsWith(@"NVIDIA\DXCache", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(targets, t => t.Id == "NvidiaGlCache" && t.Path.EndsWith(@"NVIDIA\GLCache", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(targets, t => t.Id == "DirectXShaderCache" && t.Path.EndsWith("D3DSCache", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CleanTargetsAsync_RemovesRegularShadersAndGracefullySkipsLockedFile()
    {
        // Review Focus #5:
        // Creates two files in fake DXCache; keeps a FileStream with FileShare.None open on one file.
        // CleanTargetsAsync deletes the unlocked file, reports FreedBytes > 0, DeletedFiles == 1,
        // and LockedOrSkippedFiles >= 1 without throwing.
    }

    [Fact]
    public void DiskCleanupService_IncludesShaderCacheItemsWithNonEmptyDisplayNames()
    {
        var items = DiskCleanupService.GetCleanupItems();
        Assert.Contains(items, i => i.Id == "NvidiaDxCache" && !string.IsNullOrWhiteSpace(i.Name));
        Assert.Contains(items, i => i.Id == "NvidiaGlCache" && !string.IsNullOrWhiteSpace(i.Name));
        Assert.Contains(items, i => i.Id == "DirectXShaderCache" && !string.IsNullOrWhiteSpace(i.Name));
    }

    public void Dispose() => _tempDir.Delete(recursive: true);
}
```

- [ ] **Step 2: Correr testes para confirmar falha**

Run: `dotnet test optimizerDuck.slnx -c Release --filter-class "*NvidiaShaderCacheServiceTests*"`
Expected: FAIL.

- [ ] **Step 3: Implementar `NvidiaShaderCacheService.cs` e integrar em `CleanupItem.cs` e `DiskCleanupService.cs`**

- Em `CleanupItem.cs`: adicionar `public string? FallbackName { get; init; }` e `public string? FallbackDescription { get; init; }`, fazendo `Name => !string.IsNullOrEmpty(NameKey) ? Loc.Instance[NameKey] : FallbackName ?? string.Empty;` (e igual para `Description`).
- Em `DiskCleanupService.GetCleanupItems()`: acrescentar os 3 itens de `NvidiaShaderCacheService.GetDefaultTargetDescriptors(localAppData)` com `IsSelected = false` por defeito (opt-in consciente na *Limpeza de Disco* porque jogos recompilam shaders na primeira abertura) e `Icon = SymbolRegular.DeveloperBoard24`.
- Em `NvidiaShaderCacheService`: usar `DiskCleanupTree.Process(target.Path, target.Id, _tempDirectory, delete: true/false, cancellationToken)` — herda toda a proteção contra junctions, symlinks e path traversal.

- [ ] **Step 4: Compilar e correr testes (ShaderCache + DiskCleanup + LanguageManager)**

Run: `dotnet build optimizerDuck.slnx -c Release --no-restore; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet test optimizerDuck.slnx --no-build -c Release --filter-class "*NvidiaShaderCacheServiceTests*"; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet test optimizerDuck.slnx --no-build -c Release --filter-class "*DiskCleanup*"; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet test optimizerDuck.slnx --no-build -c Release --filter-class "*LanguageManagerTests*"`
Expected: PASS em todas as suites.

- [ ] **Step 5: Commit**

```powershell
git add optimizerDuck/SudModules/Nvidia/Services/NvidiaShaderCacheService.cs optimizerDuck/Domain/Optimizations/Models/Cleanup/CleanupItem.cs optimizerDuck/Services/UI/DiskCleanupService.cs optimizerDuck.Test/SudModules/Nvidia/NvidiaShaderCacheServiceTests.cs
git commit -m "feat(nvidia): add safe shader cache cleanup and expose DXCache/GLCache/D3DSCache in Disk Cleanup"
```

---

### Task 6: Interface WPF `NVIDIA & GPU Pro`, DI, Navegação e Validação Final

**Files:**
- Create: `optimizerDuck/SudModules/Nvidia/ViewModels/NvidiaPageViewModel.cs`
- Create: `optimizerDuck/SudModules/Nvidia/Views/NvidiaPage.xaml`
- Create: `optimizerDuck/SudModules/Nvidia/Views/NvidiaPage.xaml.cs`
- Modify: `optimizerDuck/ApplicationServiceCollectionExtensions.cs:81-91`
- Modify: `optimizerDuck/UI/Windows/MainWindow.xaml:90-98`
- Test: `optimizerDuck.Test/SudModules/Nvidia/NvidiaPageViewModelTests.cs`

**Interfaces:**
- Consumes: `SystemInfoService`, `NvidiaTelemetryService`, `NvidiaProfileService`, `GsyncWizardService`, `NvidiaShaderCacheService`, `ISnackbarService`.
- Produces: página navegável **NVIDIA & GPU Pro** no menu lateral do `SUD Optimizer`, 100% assíncrona com `CancellationToken` em `OnNavigatedFrom`, degradação graciosa em PCs sem GPU NVIDIA e feedback claro por `ISnackbarService`.

- [ ] **Step 1: Escrever testes unitários de ViewModel em `NvidiaPageViewModelTests.cs`**

```csharp
namespace optimizerDuck.Test.SudModules.Nvidia;

public sealed class NvidiaPageViewModelTests
{
    [Fact]
    public async Task RefreshCommand_WhenNoNvidiaGpu_SetsInformationalStateAndDisablesNvidiaActions()
    {
        // Review Focus #1:
        // Telemetry returns NvidiaAvailability.NoNvidiaGpu -> HasNvidiaGpu == false,
        // CanApplyGsyncPreset == false, CanApplyGameProfiles == false, StatusSeverity == Informational.
    }

    [Fact]
    public async Task ApplyAndRevertGsyncPresetCommand_UpdatesStatusAndShowsSnackbar()
    {
        // With fake INvApiDrsClient and 144 Hz display stub:
        // RefreshCommand populates RecommendedMaxFps == 140 and CanApplyGsyncPreset == true;
        // ApplyGsyncPresetCommand sets CanRevertGsyncPreset == true and emits Success snackbar;
        // RevertGsyncPresetCommand clears CanRevertGsyncPreset and emits Info snackbar.
    }
}
```

- [ ] **Step 2: Correr testes para confirmar falha**

Run: `dotnet test optimizerDuck.slnx -c Release --filter-class "*NvidiaPageViewModelTests*"`
Expected: FAIL.

- [ ] **Step 3: Implementar `NvidiaPageViewModel.cs`, `NvidiaPage.xaml` (+ `.xaml.cs`) e registar DI/Navegação**

- `NvidiaPageViewModel`: segue o padrão exato de `NetworkPageViewModel` (`ViewModel`, `IDisposable`, `_scanCts` cancelado em `OnNavigatedFrom()`, `IsScanning`/`IsApplyingChange` com `[NotifyPropertyChangedFor]`).
  - Comandos:
    - `RefreshCommand` (executa Raio-X + leitura NVDRS + deteção de monitor + descoberta de jogos + scan de Shader Cache em paralelo)
    - `ApplyGsyncPresetCommand` e `RevertGsyncPresetCommand` (com seletor de Shader Cache `10 GB` / `Ilimitado`)
    - `ApplyGameMaxPerformanceCommand(DetectedGameProfile)` e `RevertGamePowerModeCommand(DetectedGameProfile)` e `AddCustomGameExecutableCommand` (`OpenFileDialog` filtrado para `*.exe`)
    - `CleanShaderCacheCommand`
- `NvidiaPage.xaml`: segue o estilo Fluent/WPF-UI de `NetworkPage.xaml` (`PageRootStyle`, `PageTitleStyle`, `SectionHeaderStyle`, `ui:InfoBar`, `ui:CardControl`, `ui:Card`):
  1. Banner informativo condicional quando `!HasNvidiaGpu` (AMD/Intel) — explicando que o sistema não tem GPU NVIDIA e ocultando/desativando controlos NVDRS sem erros.
  2. **1. Raio-X em Tempo Real** (Modelo GPU, Driver, P-State, Temperatura, Clocks GPU/VRAM, ReBAR `BAR1` vs VRAM, PCIe Gen/Width atual vs máx, HAGS, + `InfoBar` contextual de Motherboard/BIOS quando existir dica).
  3. **2. Assistente G-Sync / Monitor High-Hz** (Monitor detetado + `Hz` → `Hz − 4 FPS`, seletor Shader Cache `10 GB` vs `Ilimitado`, resumo do estado atual NVDRS + botões *Aplicar Preset Ideal* e *Reverter*).
  4. **3. Perfis Inteligentes por Jogo (NVDRS)** (indicador do Perfil Global `Normal`, lista de jogos DX11 detetados com estado + botões *Desempenho Máximo* / *Reverter* + botão *Adicionar Jogo (.exe)*).
  5. **4. Limpeza Segura de Shader Cache** (`DXCache`, `GLCache`, `D3DSCache` com tamanho formatado e botão *Limpar Shader Cache*).
- `ApplicationServiceCollectionExtensions.cs`: registar `INvApiDrsClient` (`NvApiDrsNativeClient`), `NvidiaTelemetryService`, `NvidiaProfileService`, `GsyncWizardService`, `NvidiaShaderCacheService`, `NvidiaPageViewModel` e `NvidiaPage` como singletons.
- `MainWindow.xaml`: adicionar `xmlns:sudNvidia="clr-namespace:optimizerDuck.SudModules.Nvidia.Views"` e o `FilledNavigationViewItem` `Content="NVIDIA &amp; GPU Pro"` `Icon="{ui:SymbolIcon DeveloperBoard24}"` `TargetPageType="{x:Type sudNvidia:NvidiaPage}"` logo após `Rede &amp; Router`.

- [ ] **Step 4: Executar verificação completa (Release build + toda a suite xUnit + validação de DI)**

Run:
```powershell
dotnet build optimizerDuck.slnx --configuration Release --no-restore
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -longRunning 30
```
Expected: 0 warnings, 0 errors, 100% dos testes passam (incluindo `OptimizationValidationTests`, `LanguageManagerTests`, `Network` e toda a nova suite `Nvidia`).

- [ ] **Step 5: Commit final da Fase 2**

```powershell
git add optimizerDuck/SudModules/Nvidia/ optimizerDuck/ApplicationServiceCollectionExtensions.cs optimizerDuck/UI/Windows/MainWindow.xaml optimizerDuck.Test/SudModules/Nvidia/NvidiaPageViewModelTests.cs
git commit -m "feat(nvidia): add NVIDIA & GPU Pro page and integrate into SUD Optimizer navigation"
```
