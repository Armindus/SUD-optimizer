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
├── src\optimizerDuck\                # Núcleo upstream (alterações mínimas: nav + branding)
│   ├── Assets\Sud\                   # Emblema SW (.ico / .png), logo claro/escuro para relatórios
│   └── SudModules\                   # Todo o código novo isolado aqui
│       ├── Diagnostics\              # Score 0–100, Escudo Visual, Radar CPU, Exportador HTML/MD
│       ├── Network\                  # Duplo NAT, Benchmark/Troca DNS, Wi-Fi/USB, Scan LAN
│       └── Nvidia\                   # Raio-X NVSMI/NVAPI, Perfis NVDRS por jogo, G-Sync, Shaders
└── docs\superpowers\specs\           # Especificação e planos de implementação
```

### 4.2. Identidade Visual SUDweb
- **Emblema SW:** recortar o símbolo circular **SW** (verde-lima → turquesa → azul) de `C:\SUDweb Work\logo-transparent.png` para gerar `sud-optimizer.ico` (barra de tarefas/janela) e ícone da barra lateral, acompanhado pelo título nativo **SUD Optimizer** (legível tanto em Dark Mode quanto Light Mode).
- **Relatórios HTML para clientes:** usar o logótipo completo `logo-transparent.png` embutido em base64 (100% offline), com tema limpo e secção *Antes vs Depois*.
- **Atribuição GPL v3:** rodapé discreto em *Configurações / Sobre* e `README.md`: *"SUD Optimizer — desenvolvido sobre a base open-source optimizerDuck (itsfatduck), licença GNU GPL v3.0."*

---

## 5. Roadmap em 3 Fases (Recomendação de Ordem Técnica)

> **Porquê esta ordem?** Começar pelo módulo **Rede & Router** (100% APIs nativas do Windows/.NET, zero dependências externas) permite validar imediatamente o padrão de páginas, `revert.json` e build `.NET 10` no fork. De seguida, o **Módulo NVIDIA Pro** (que envolve interoperabilidade nativa `NVAPI`/`NVDRS`) e, por fim, o **Diagnóstico + Relatório Técnico**, que agrega os dados das fases anteriores num Score 0–100 e relatório HTML pronto a entregar!

```mermaid
flowchart LR
    F0["Fase 0: Base & Branding\nFork + .NET 10 SDK\nÍcone SW + GPL v3"] --> F1["Fase 1: Rede & Router\nDuplo NAT + DNS + Wi-Fi/USB\nScan LAN + Bufferbloat"]
    F1 --> F2["Fase 2: NVIDIA & GPU Pro\nRaio-X ReBAR/P-State/HAGS\nPerfis NVDRS + G-Sync"]
    F2 --> F3["Fase 3: Técnico & Escudo\nScore 0-100 + Escudo Visual\nRadar CPU + Relatório HTML"]
```

### Fase 0 — Fundação & Branding SUDweb
- Fork/clone de `itsfatduck/optimizerDuck` para `C:\SUDweb Work\SUD-Optimizer` com remoto `upstream` configurado.
- Instalação do **.NET 10 SDK** (verificado hoje: apenas runtimes `.NET 8` instalados atualmente; `git 2.54` já está pronto).
- Aplicação do branding **SUD Optimizer** (emblema SW, título, atribuição GPL v3) e validação do build portátil `.exe`.

### Fase 1 — Página `Rede & Router` (`SudModules/Network`)
1. **Detetor de Duplo NAT & Rota:** traceroute curto (4 saltos) que identifica dois IPs privados em cascata (ex: `192.168.1.1 → 192.168.0.1`), identifica passivamente o fabricante/modelo do router local e gera guia contextual para *Modo Ponto de Acesso*.
2. **Benchmark & Troca de DNS (sem cortar ligações):** mede latência real do DNS atual vs **Cloudflare (`1.1.1.1`)**, **Google (`8.8.8.8`)** e **Quad9 (`9.9.9.9`)**, troca em 1 clique via `Set-DnsClientServerAddress` + `flushdns` (sem `release/renew`) e regista undo em `revert.json`.
3. **Raio-X Wi-Fi & Adaptador USB:** lê `netsh wlan` (banda, canal, largura, sinal dBm, link Mbps), identifica adaptadores USB 1×1/2.0 e oferece interruptor de 1 clique para desativar **Suspensão Seletiva USB** + economia de energia da rede.
4. **Scan Rápido da Rede Local + Teste Velocidade/Bufferbloat:** ping sweep paralelo `/24` + tabela ARP com identificação de fabricante (OUI) e teste leve de Download/Upload para sinalizar saturação de upload.

### Fase 2 — Página `NVIDIA & GPU Pro` (`SudModules/Nvidia`)
*(Ativa automaticamente quando uma GPU NVIDIA é detetada; oculta/informativa em AMD/Intel.)*
1. **Raio-X em Tempo Real:** lê `nvidia-smi` / NVAPI e mostra **Resizable BAR (`BAR1` + endereços PCI 64-bit)**, **P-State atual (`P0` vs `P8`)**, clocks, temperatura, **PCIe Gen/Width** e **HAGS** — com dicas específicas por motherboard (ex: conflito `SR-IOV` em ASUS H410/B460).
2. **Perfis Inteligentes por Jogo (`NVDRS`):** mantém o perfil global em **`Normal`** (GPU fria em repouso) e deteta jogos leves DX11 instalados (League of Legends `Game\League of Legends.exe`, Valorant, CS2, Fortnite, etc.) para aplicar **`Preferir desempenho máximo`** apenas nesses executáveis.
3. **Assistente G-Sync / Monitor High-Hz:** lê `CurrentRefreshRate` do monitor principal e aplica em 1 clique o preset ideal: **V-Sync ON no driver + Max Frame Rate `Hz − 4` + Shader Cache `10 GB / Ilimitado` + Background App Max Frame Rate `30 FPS`**.
4. **Limpeza Segura de Shader Cache:** adiciona `NVIDIA DXCache`, `GLCache` e `D3DSCache` como opção dedicada e segura na *Limpeza de Disco*.

### Fase 3 — Diagnóstico, Escudo Visual & Relatório Técnico (`SudModules/Diagnostics`)
1. **Escudo de Apps Visuais:** deteta automaticamente `TranslucentTB`, `Rainmeter`, `TrafficMonitor`, `Wallpaper Engine` e `StartAllBack`, exibindo aviso/bloqueio protetor nos cartões que os afetam (*Desativar Efeitos Visuais*, *Apps em Segundo Plano*).
2. **Radar de "Ladrões de CPU" & Software Duplicado:** analisa processos/serviços conhecidos em segundo plano (telemetria Intel `ESRV_SVC_QUEENCREEK`, `Razer Chroma SDK`, `CrossDeviceService`, serviços órfãos de periféricos, apps duplicados) com desativação 100% reversível.
3. **Score de Saúde (0–100) + Alertas de BIOS/Hardware:** agrega CPU, RAM (XMP), GPU (ReBAR/HAGS/P-State), Discos (<15% livre, HDD com jogos), Pagefile e Rede no Dashboard.
4. **Exportação de Relatório Antes & Depois (HTML + Markdown):** gera um relatório offline único com o logótipo **SUDweb**, nota de saúde, resumo simples para leigos, lista de alterações e guia de reversão — pronto para entregar a amigos ou clientes.

---

## 6. Pré-Requisitos e Decisões em Aberto

### Ambiente já verificado no PC
- `Git 2.54.0` ✅
- Logótipos SUDweb encontrados em `C:\SUDweb Work\logo-transparent.png` e `C:\SUDweb Work\logo-header.png` ✅
- **.NET 10 SDK:** precisa de ser instalado antes da Fase 0 (`winget install Microsoft.DotNet.SDK.10`) ⏳

### Confirmação antes de avançar para o plano de implementação
1. A ordem das 3 fases (**Fase 0 Base → Fase 1 Rede → Fase 2 NVIDIA → Fase 3 Diagnóstico/Relatório**) faz sentido para ti?
2. Confirmas o uso do emblema **SW** recortado de `logo-transparent.png` como ícone da app (e o logo completo nos relatórios HTML)?
3. Vais criar primeiro o *fork* na tua conta do GitHub para clonarmos direto o teu fork, ou queres que clonemos o `itsfatduck/optimizerDuck` já para `C:\SUDweb Work\SUD-Optimizer` e ligues o teu remoto GitHub depois?
