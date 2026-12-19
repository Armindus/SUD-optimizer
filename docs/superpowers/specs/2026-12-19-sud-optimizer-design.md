# SUD Optimizer — Documento de Design

**Pasta do projeto:** `C:\SUDweb Work\SUD-Optimizer`  
**Base upstream:** [`itsfatduck/optimizerDuck`](https://github.com/itsfatduck/optimizerDuck) (C# / WPF / .NET 10 / WPF UI)  
**Licença:** GNU GPL v3.0 (crédito explícito ao `itsfatduck` no README, na janela *Sobre* e nos ficheiros de origem)  
**Data:** 2026-12-19

---

## 1. Intenção e Porquê

O **SUD Optimizer** nasce com dois objetivos claros:
1. **Ferramenta portátil de campo** (1 único `.exe` numa pen USB) para otimizar os teus próprios PCs e PCs de amigos/clientes com segurança de nível técnico (ponto de restauração, reversão total e relatório profissional Antes/Depois).
2. **Fork público open-source no GitHub** que evolui o excelente núcleo do `optimizerDuck` com os módulos que faltam na comunidade: **otimização NVIDIA moderna**, **diagnóstico/otimização real de Rede & Router** e **inteligência de hardware com proteção de apps de personalização**.

---

## 2. Metas, Não-Metas e Anti-Metas

### Metas
- **Modularidade limpa para `upstream`:** todo o código novo vive em pastas dedicadas (`SudModules/...`) com pontos de ligação mínimos no núcleo do `optimizerDuck`, facilitando futuros `git pull upstream main`.
- **Zero "tweaks placebo":** cada recomendação ou botão tem de ser verificável por medição real (ex: `BAR1 256 → 8192 MiB`, `P0 → P8`, `DNS 588 → 34 ms`, `Duplo NAT → Direto`).
- **Segurança absoluta em PCs de terceiros:** nunca aplicar alterações destrutivas sem confirmação; criar ponto de restauração, guardar estado anterior no `revert.json` e proteger automaticamente apps visuais instaladas (`TranslucentTB`, `Rainmeter`, `TrafficMonitor`, `Wallpaper Engine`).
- **Identidade visual SUDweb:** ícone e emblema **SW** (extraído de `C:\SUDweb Work\logo-transparent.png`), paleta de destaque em azul/turquesa/verde adaptada ao modo escuro Fluent/Mica, e cabeçalho SUDweb nos relatórios HTML exportados.

### Não-Metas (fora do escopo inicial)
- Não entrar automaticamente em páginas de administração de routers nem tentar credenciais/login.
- Não fazer overclock de CPU/GPU nem alterar voltagens.
- Não substituir instaladores oficiais de drivers (apenas detetar versão/problemas e orientar).

### Anti-Metas (o que tornaria o projeto um fracasso mesmo funcionando)
- Estragar o visual personalizado do utilizador (`TranslucentTB`, transparência, `Rainmeter`) ao aplicar um perfil.
- Deixar a placa NVIDIA presa em `P5` (495 MHz) em jogos leves DX11 ou presa em `P0` (55 °C) em repouso.
- Perder a portabilidade de executável único ou introduzir telemetria.

---

## 3. Abordagens Consideradas e Decisão

| Abordagem | Descrição | Trade-off | Decisão |
|---|---|---|---|
| **Opção 1 — Fork Modular do `optimizerDuck`** | Fork em C#/WPF/.NET 10 com módulos isolados em `SudModules/` | Preso a C#/.NET 10 e GPL v3; começa com 80% pronto (UI, `revert.json`, multi-idioma, 50+ tweaks) | **Escolhida** |
| **Opção 2 — App Companion do Zero** | Nova app independente só com NVIDIA + Rede + Relatório | Liberdade de licença, mas obriga a correr 2 apps em clientes e recriar toda a UI/undo | Descartada |
| **Opção 3 — Fork Modular + PRs Upstream** | Igual à Opção 1, submetendo módulos universais como PR ao original | Exige coordenação com o autor original; pode ser feita depois de estabilizar a v1 | Aberta para o futuro |

---

## 4. Arquitetura e Branding

### 4.1. Estrutura de Pastas (Isolamento Modular)
```text
C:\SUDweb Work\SUD-Optimizer\
├── optimizerDuck\                    # Núcleo upstream (alterações mínimas: nav + branding + DI)
│   ├── Assets\Sud\                   # Emblema SW (.ico / .png), logo claro/escuro para relatórios
│   └── SudModules\                   # Todo o código novo isolado aqui
│       ├── Network\                  # [Fase 1 ✅] Duplo NAT, Benchmark/Troca DNS, Wi-Fi/USB, Scan LAN
│       ├── Nvidia\                   # [Fase 2 🔜] Raio-X NVSMI/NVAPI, Perfis NVDRS por jogo, G-Sync, Shaders
│       ├── Diagnostics\              # [Fase 3] Scan Automático, Score Antes/Depois, Escudo Visual, Radar CPU, Relatório HTML/MD
│       └── Maintenance\              # [Fase 4] Plano SUD Ultimate, Reparação (DISM/SFC/WU), Updates Só Segurança, Winget
├── optimizerDuck.Test\SudModules\    # Testes unitários xUnit por módulo
└── docs\superpowers\                 # Especificação (specs/) e planos de implementação (plans/)
```

### 4.2. Identidade Visual SUDweb
- **Emblema SW:** recortar o símbolo circular **SW** (verde-lima → turquesa → azul) de `C:\SUDweb Work\logo-transparent.png` para gerar `sud-optimizer.ico` (barra de tarefas/janela) e ícone da barra lateral, acompanhado pelo título nativo **SUD Optimizer** (legível tanto em Dark Mode quanto Light Mode).
- **Relatórios HTML para clientes:** usar o logótipo completo `logo-transparent.png` embutido em base64 (100% offline), com tema limpo e secção *Antes vs Depois*.
- **Atribuição GPL v3:** rodapé discreto em *Configurações / Sobre* e `README.md`: *"SUD Optimizer — desenvolvido sobre a base open-source optimizerDuck (itsfatduck), licença GNU GPL v3.0."*

---

## 5. Roadmap em 4 Fases (Ordem Técnica & Progresso)

> **Porquê esta ordem?** Começar pelo módulo **Rede & Router** (100% APIs nativas do Windows/.NET, zero dependências externas) validou imediatamente o padrão de páginas, undo persistido e build `.NET 10` no fork. De seguida entra o **Módulo NVIDIA Pro** (interoperabilidade nativa `nvidia-smi`/`NVAPI`/`NVDRS`), depois o **Scan Automático + Score Antes/Depois + Escudo Visual & Relatório Técnico** (que agrega os dados reais das fases anteriores) e, por fim, **Manutenção Pro, Energia & Winget** (os extras práticos inspirados no WinUtil, implementados de forma nativa, segura e reversível).

```mermaid
flowchart LR
    F0["Fase 0 ✅\nBase & Branding\nFork + .NET 10 + SW"] --> F1["Fase 1 ✅\nRede & Router\nDuplo NAT + DNS\nWi-Fi/USB + Scan LAN"]
    F1 --> F2["Fase 2 🔜\nNVIDIA & GPU Pro\nRaio-X ReBAR/P-State/HAGS\nPerfis NVDRS + G-Sync"]
    F2 --> F3["Fase 3\nScan Auto & Relatório\nScore Antes/Depois 0-100\nEscudo Visual + Radar CPU"]
    F3 --> F4["Fase 4\nManutenção & Winget\nPlano SUD Ultimate\nReparação + Updates + Winget"]
```

### Fase 0 — Fundação & Branding SUDweb ✅ *(Concluída em `master`)*
- Fork/clone de `itsfatduck/optimizerDuck` para `C:\SUDweb Work\SUD-Optimizer` com remoto `upstream` configurado.
- **.NET 10 SDK** instalado e validado em build `Release` e suite `xUnit`.
- Branding **SUD Optimizer** aplicado (emblema SW em `Assets/Sud/`, título nativo, atribuição GPL v3 em `README.md` e `SettingsPage`).

### Fase 1 — Página `Rede & Router` (`SudModules/Network`) ✅ *(Concluída em `master`)*
1. **Detetor de Duplo NAT & Rota:** traceroute ICMP TTL curto (até 5 saltos) que identifica dois IPs privados RFC1918 em cascata ou CGNAT (`100.64.0.0/10`), faz fingerprint HTTP passivo do router local (timeout 2 s, sem redirects/auth) e apresenta guia contextual para *Modo Ponto de Acesso*.
2. **Benchmark & Troca de DNS (sem cortar ligações):** mede latência real via UDP DNS porta 53 do DNS atual vs **Cloudflare (`1.1.1.1`)**, **Google (`8.8.8.8`)** e **Quad9 (`9.9.9.9`)**, troca em 1 clique via `Set-DnsClientServerAddress` + `flushdns` (nunca `release/renew`) e persiste baseline de undo em `%LocalAppData%\optimizerDuck\Revert\sud-dns-undo.json`.
3. **Raio-X Wi-Fi & Adaptador USB:** parser multi-idioma (EN/PT) de `netsh wlan show interfaces` (banda, canal, sinal %, RSSI dBm, link Rx/Tx Mbps), deteção de adaptadores USB e interruptor reversível para **Suspensão Seletiva USB**.
4. **Scan Rápido da Rede Local:** ping sweep paralelo `/24` limitado a 254 hosts + tabela ARP multi-idioma com mapa OUI de fabricantes comuns.

### Fase 2 — Página `NVIDIA & GPU Pro` (`SudModules/Nvidia`) 🔜 *(Próxima)*
*(Ativa automaticamente quando uma GPU NVIDIA é detetada; exibe estado informativo limpo em sistemas AMD/Intel sem falhar.)*
1. **Raio-X em Tempo Real:** lê `nvidia-smi -q -x` (XML independente de idioma) e o registo/sistema para mostrar **Resizable BAR (`BAR1` MiB vs VRAM total)**, **P-State atual (`P0` vs `P8`)**, clocks GPU/VRAM, temperatura, **PCIe Gen/Width (atual vs máximo)**, consumo (quando suportado) e **HAGS (`HwSchMode`)** — com dicas contextuais por motherboard (ex: conflito `SR-IOV` em placas ASUS H410/B460/H510/B560).
2. **Perfis Inteligentes por Jogo (`NVDRS` nativo via `nvapi64.dll`):** mantém o perfil global em **`Normal` (`Optimal Power`)** para manter a GPU fria em repouso (`P8`), deteta jogos leves DX11 instalados (League of Legends `Game\League of Legends.exe`, Valorant, CS2, Fortnite, Rocket League, etc. via caminhos Steam/Riot/Epic/custom) e aplica **`Preferir desempenho máximo`** apenas nesses executáveis, persistindo o estado anterior para reversão total.
3. **Assistente G-Sync / Monitor High-Hz:** lê a taxa de atualização real (`CurrentRefreshRate`) do monitor principal via API Win32 (`EnumDisplaySettings`), calcula o limite `Hz − 4` (ex: `144 Hz → 140 FPS`, `165 Hz → 161 FPS`) e aplica em 1 clique o preset no perfil global `NVDRS`: **V-Sync ON no driver + Max Frame Rate `Hz − 4` (`FRL_FPS_ID`) + Background App Max Frame Rate `30 FPS` (`APPIDLE_DYNAMIC_FRL_FPS_ID`) + Shader Cache `10 GB` ou `Ilimitado` (`PS_SHADERDISKCACHE_MAX_SIZE_ID`)**, com reversão em 1 clique para os valores anteriores exatos.
4. **Limpeza Segura de Shader Cache:** adiciona limpeza dedicada e segura (reutilizando `DiskCleanupTree`, imune a symlinks/junctions) de `NVIDIA DXCache` (`%LocalAppData%\NVIDIA\DXCache`), `NVIDIA GLCache` (`%LocalAppData%\NVIDIA\GLCache`) e `DirectX Shader Cache` (`%LocalAppData%\D3DSCache`) tanto na página *NVIDIA & GPU Pro* como na *Limpeza de Disco*.

### Fase 3 — Scan Automático, Score Antes/Depois, Escudo Visual & Relatório Técnico (`SudModules/Diagnostics`)
1. **Scan Automático ao Arrancar + Snapshots Antes/Depois:** ao abrir o **SUD Optimizer** (em background, sem bloquear a UI), recolhe automaticamente um **Snapshot Inicial ("Antes")** cobrindo GPU (`ReBAR`, `HAGS`, `P-State`), Rede (`Duplo NAT`, `DNS ms`, `Suspensão USB`), Sistema/Energia (Plano de energia ativo, Windows Update, Pagefile), Armazenamento (`<15%` livre, jogos em HDD) e Processos/Serviços em segundo plano. Após aplicar otimizações, o **Re-Scan ("Depois")** calcula o diferencial medido em cada métrica e guarda sessões em `%LocalAppData%\optimizerDuck\Sessions\` (com botão *"Nova Sessão"* para otimização de PCs de clientes).
2. **Score de Saúde (0–100) Transparente (Antes → Depois):** pontuação composta por 5 pilares verificáveis (*GPU & Gráficos*, *Rede & DNS*, *Sistema & Energia*, *Armazenamento & Limpeza*, *Processos & Privacidade*), exibida em destaque no Dashboard com comparação direta `Antes → Depois` (ex: `61/100 → 92/100 (+31)`). Cada ponto perdido aponta para uma causa real medida e uma ação de 1 clique.
3. **Escudo de Apps Visuais:** deteta automaticamente `TranslucentTB`, `Rainmeter`, `TrafficMonitor`, `Wallpaper Engine` e `StartAllBack`, exibindo aviso/bloqueio protetor nos cartões que os afetam (*Desativar Efeitos Visuais*, *Apps em Segundo Plano*, transparência).
4. **Radar de "Ladrões de CPU" & Software Duplicado:** analisa processos/serviços conhecidos em segundo plano (telemetria Intel `ESRV_SVC_QUEENCREEK`, `Razer Chroma SDK`, `CrossDeviceService`, serviços órfãos de periféricos, apps duplicados) com desativação 100% reversível via `RevertManager`.
5. **Exportação de Relatório Antes & Depois (HTML + Markdown):** gera um relatório offline único com o logótipo **SUDweb** embutido em base64, evolução do Score `Antes → Depois`, tabela de ganhos reais medidos, resumo simples para leigos, lista de alterações aplicadas e guia de reversão — pronto para entregar a amigos ou clientes.

### Fase 4 — Manutenção Pro, Energia & Winget (`SudModules/Maintenance`) *(Extras inspirados no WinUtil)*
*(Funcionalidades práticas consagradas no ecossistema WinUtil, reescritas 100% em C#/.NET nativo — zero scripts remotos `irm | iex`, zero bloat, totalmente auditáveis e reversíveis onde aplicável.)*
1. **Plano de Energia `SUD Ultimate`:** cria/ativa um esquema de energia próprio baseado em *Ultimate Performance* (`e9a42b02-d5df-448d-aa00-03f14749eb61`, com fallback automático para *High Performance* quando o OEM oculta o esquema), configura *PCIe Link State Power Management* = `Off`, *Suspensão Seletiva USB* = `Desativada` e diferencia automaticamente **Desktop (AC)** vs **Portátil (respeitando poupança em bateria DC)**. Regista o GUID anterior no `RevertManager` para reversão limpa.
2. **Caixa de Ferramentas de Reparação do Windows:** ações oficiais com consola de progresso ao vivo e confirmação explícita:
   - **Integridade do Sistema:** verificação prévia só-leitura (`DISM /CheckHealth` / `ScanHealth`) + reparação completa (`DISM /Online /Cleanup-Image /RestoreHealth` seguido de `sfc /scannow`).
   - **Reset Seguro do Windows Update:** para `wuauserv`, `bits` e `cryptsvc`, limpa/renomeia `SoftwareDistribution` e `catroot2` de forma segura, e reinicia os serviços.
   - **Reset da Pilha de Rede (Opt-in com reinício):** `ipconfig /flushdns`, `netsh winsock reset` e `netsh int ip reset`, claramente separado da troca rápida de DNS por exigir reinício do PC.
3. **Windows Update — Modo "Só Segurança" (Security Updates Only):** aplica políticas oficiais de adiamento de grandes versões (*Feature Updates* adiados 365 dias, *Quality Updates* adiados 4 dias, mantendo patches de segurança críticos e `NoAutoRebootWithLoggedOnUsers = 1`). 100% reversível via `RevertManager`, com deteção da edição do Windows (`Pro`/`Enterprise`/`Education` vs `Home`, avisando explicitamente quando o Windows Home ignora políticas `WindowsUpdate\AU` — zero placebo).
4. **Instalador & Atualizador `Winget`:** interface nativa sobre o `winget.exe` oficial (`--id <ExactId> --exact --silent --accept-package-agreements --accept-source-agreements`), com deteção automática de disponibilidade do `winget`, catálogo curado útil em campo (*Essenciais*: 7-Zip, Notepad++, Everything, VLC, ShareX; *Browsers*: Firefox, Brave, Chrome; *Gaming/GPU*: Steam, Discord, MSI Afterburner, GPU-Z, HWiNFO64, DDU; *Runtimes*: VC++ Redistributables, .NET Desktop Runtime) e **Atualizador de Apps** que lista primeiro os upgrades disponíveis (`winget upgrade`) para o técnico escolher o que atualizar.

---

## 6. Estado do Ambiente e Próximos Passos

### Ambiente verificado no PC
- `Git 2.54.0` ✅
- **.NET 10 SDK** instalado e testado (`Release` build + `xUnit` suite) ✅
- Logótipos SUDweb aplicados em `optimizerDuck/Assets/Sud/sud-icon.ico` e `sud-emblem.png` ✅
- **Fase 0 + Fase 1 (`Rede & Router`)** integradas em `master` ✅
- Hardware local de validação NVIDIA disponível (`NVIDIA GeForce RTX 4060`, `nvidia-smi` ativo) ✅

### Próximo marco
- **Plano e execução da Fase 2 (`NVIDIA & GPU Pro`)** em `docs/superpowers/plans/2026-12-19-sud-optimizer-phase2-nvidia.md`, seguido das Fases 3 e 4.
