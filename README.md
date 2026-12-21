<div align="center">

<img src="./.github/assets/sud-optimizer-banner.png" alt="SUD Optimizer by SUDweb" width="760" />

# SUD Optimizer

**A free, open-source, reversible Windows 10 & 11 optimization, diagnostics, NVIDIA GPU tuning, network analysis, and system maintenance suite — built by [SUDweb](https://sudweb.pt).**

[![Release](https://img.shields.io/github/v/release/Armindus/SUD-optimizer?style=flat-square&color=2DD4BF&label=Release)](https://github.com/Armindus/SUD-optimizer/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/Armindus/SUD-optimizer/total?style=flat-square&color=0EA5E9&label=Downloads)](https://github.com/Armindus/SUD-optimizer/releases)
[![License: GPL v3](https://img.shields.io/badge/License-GPL%20v3.0-2DD4BF?style=flat-square)](./LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0%20WPF-0284C7?style=flat-square)](https://dotnet.microsoft.com/download)
[![Windows 10/11](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0F766E?style=flat-square)](https://github.com/Armindus/SUD-optimizer/releases)

**[Download Latest Release](https://github.com/Armindus/SUD-optimizer/releases/latest) · [Official Website (sudweb.pt)](https://sudweb.pt) · [Report an Issue](https://github.com/Armindus/SUD-optimizer/issues) · [Third-Party Notices](./THIRD-PARTY-NOTICES.md)**

</div>

---

## Why SUD Optimizer?

Most Windows "tweakers" rely on opaque scripts, placebo registry edits, or destructive removals that break custom desktop setups and leave no way back.

**SUD Optimizer** is built around four engineering principles:
- **Zero placebo tweaks:** every recommendation is tied to a real, measurable metric (`BAR1 256 → 8192 MiB`, `P0 → P8`, `DNS 588 → 34 ms`, `Double NAT → Direct`, `Bufferbloat grade A+–F`, `Health Score Before → After`).
- **Reversible by design:** creates Windows System Restore points, records exact before-states in `%LocalAppData%\optimizerDuck\Revert\`, and verifies restoration before clearing undo baselines.
- **Visual App Shield:** automatically detects customization apps (`TranslucentTB`, `Wallpaper Engine`, `Lively Wallpaper`, `Rainmeter`, `StartAllBack`, `ExplorerPatcher`, `Windhawk`) and warns before applying tweaks that would break their appearance.
- **Portable & 100% native C#/.NET 10:** ships as a single self-contained `.exe` for USB field kits — zero telemetry, zero remote PowerShell (`irm | iex`) scripts.

---

## Screenshots

<table>
  <tr>
    <td align="center" width="50%">
      <img src="./.github/assets/screenshots/01-dashboard.png" alt="SUD Optimizer Dashboard" /><br />
      <sub><b>Dashboard &amp; Hardware Overview</b></sub>
    </td>
    <td align="center" width="50%">
      <img src="./.github/assets/screenshots/02-diagnostics.png" alt="Diagnostics &amp; Before/After Health Score" /><br />
      <sub><b>Diagnostics, 0–100 Health Score &amp; Before/After Deltas</b></sub>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <img src="./.github/assets/screenshots/03-nvidia.png" alt="NVIDIA &amp; GPU Pro" /><br />
      <sub><b>NVIDIA &amp; GPU Pro — Telemetry, G-Sync &amp; Per-Game Profiles</b></sub>
    </td>
    <td align="center" width="50%">
      <img src="./.github/assets/screenshots/04-network.png" alt="Network, Wi-Fi &amp; Router Diagnostics" /><br />
      <sub><b>Network &amp; Router — Double NAT, Wi-Fi USB &amp; DNS Benchmark</b></sub>
    </td>
  </tr>
</table>

---

## Key Features

### 1. Diagnostics, 0–100 Health Score & Offline Client Reports (`Diagnóstico & Relatório`)
- **Automatic Hardware & Health Scan:** captures a read-only baseline snapshot across **5 weighted pillars** (*GPU & Graphics*, *Network & DNS*, *System & Power*, *Storage*, *Processes & Privacy*) without penalizing non-NVIDIA, Ethernet-only, or laptop PCs.
- **Before vs. After Sessions:** preserves your initial baseline across rescans to quantify exact measured gains (`Score Delta` + per-metric deltas), with a **New Session** button for servicing multiple PCs.
- **CPU Hog Radar & Duplicate Software Detector:** identifies known background telemetry/peripheral services and scheduled tasks with one-click reversible disable/revert, plus flags conflicting browsers or multiple antivirus suites.
- **100% Offline HTML & Markdown Report Exporter:** generates a print-ready HTML report (embedded Base64 logo, inline CSS, zero external CDNs, strict HTML encoding) and Markdown summary with exact revert paths.

### 2. NVIDIA & GPU Pro (`NVIDIA & GPU Pro`)
- **Real-Time Telemetry (`nvidia-smi -q -x`):** displays **Resizable BAR (`BAR1` vs. total VRAM)**, current **P-State (`P0`–`P8`)**, GPU/VRAM clocks, temperature, PCIe Gen/Width, power draw, and **HAGS (`HwSchMode`)**, with motherboard-specific BIOS hints (e.g., ASUS `SR-IOV` conflict).
- **Anti-Meta Per-Game Power Profiles (Native `NVDRS` / `nvapi64.dll`):** keeps the **Global** NVIDIA profile at `Normal` (so the GPU stays cool at idle in `P8`), while applying `Prefer Maximum Performance` only to detected light DX11 titles (*League of Legends*, *VALORANT*, *CS2*, *Fortnite*, *Rocket League*, or custom `.exe` paths) — fully reversible.
- **G-Sync / High-Hz Global Wizard:** detects primary monitor refresh rate via Win32 `EnumDisplaySettings`, computes the recommended `Hz − 4` FPS cap (e.g., `144 Hz → 140 FPS`), and applies driver V-Sync + Max Frame Rate + `30 FPS` background cap + `10 GB`/Unlimited Shader Cache in one click with exact revert.
- **Safe Shader Cache Cleaner:** symlink/junction-safe cleanup of NVIDIA `DXCache`, `GLCache`, and DirectX `D3DSCache`.

### 3. Network & Router Diagnostics (`Rede & Router`)
- **Double NAT & CGNAT Detector:** short-TTL ICMP traceroute identifying cascaded RFC 1918 private hops or CGNAT (`100.64.0.0/10`), passive local router HTTP fingerprinting, and Access Point mode guidance.
- **Zero-Drop DNS Benchmark & Switcher:** measures real UDP port-53 query latency against current DNS, **Cloudflare (`1.1.1.1`)**, **Google (`8.8.8.8`)**, and **Quad9 (`9.9.9.9`)**, switches DNS without dropping active connections (`flushdns`, never `release/renew`), and persists exact revert baselines.
- **Speed & Bufferbloat Test:** measures download/upload throughput alongside idle vs. loaded latency jitter and assigns an **A+ to F** Bufferbloat grade.
- **Wi-Fi & USB Adapter X-Ray + LAN Scanner:** multi-language `netsh wlan` diagnostics (band, channel, RSSI, Rx/Tx link speed), reversible **USB Selective Suspend** toggle, and parallel `/24` ARP LAN device discovery with OUI vendor lookup.

### 4. Pro Maintenance, Power Plan & Winget (`Manutenção & Winget`)
- **`SUD Ultimate` Power Plan:** duplicates *Ultimate Performance* (with automatic fallback to *High Performance* / *Balanced*), disables PCIe ASPM and USB Selective Suspend on AC power, automatically preserves safe battery power-saving values on **Laptops (DC)**, and reverts cleanly to the previous plan.
- **Windows Repair Toolbox:** official audited tools with live streaming console output, confirmation dialogs, and safe cancellation:
  - Read-only system health scan (`DISM /CheckHealth` + `/ScanHealth`)
  - Full image & file repair (`DISM /RestoreHealth` + `sfc /scannow`)
  - Safe Windows Update reset (non-destructive `.sud.bak.*` folder rename + guaranteed reverse-order service restart)
  - Opt-in Network Stack reset (`flushdns` + `winsock reset` + `int ip reset`)
- **Windows Update "Security Updates Only":** applies official Microsoft deferral policies (*Feature Updates +365 days*, *Quality Updates +4 days*, `NoAutoRebootWithLoggedOnUsers = 1`), 100% reversible — and **refuses placebo writes on Windows Home** (which ignores GPO deferral policies).
- **Native Winget Installer & Upgrader:** curated field catalog (*Essentials*, *Browsers*, *Gaming & Hardware*, *Runtimes*) plus live `winget upgrade` scanner using strict package ID allow-listing and `ProcessStartInfo.ArgumentList` isolation.

### 5. Core Windows Optimization Engine (Inherited from `optimizerDuck`)
- 50+ categorized Windows Performance, Privacy, Gaming, UI, and Services optimizations with live state probing and full `RevertManager` undo.
- Windows Customization, Bloatware Manager, Startup Manager, Scheduled Tasks Manager, and Disk Cleanup.
- Full Dark / Light / High Contrast Fluent 2 theming and multi-language UI support.

---

## Safety & Reversibility

| Data Location | Purpose |
|---|---|
| `%LocalAppData%\optimizerDuck\Revert\` | Atomic first-write-wins undo baselines for core tweaks, DNS, NVDRS profiles, CPU hog radar, `SUD Ultimate` power plan, and Windows Update policies |
| `%LocalAppData%\optimizerDuck\Sessions\` | Persistent Before/After diagnostic session snapshots (`current-session.json`) |
| Windows System Restore | Automatic restore point (`SUD Optimizer Restore Point`) before applying optimizations |

---

## Download & Usage

1. Download the latest self-contained executable (`SUD-Optimizer-v1.0.0-win-x64.exe`) from **[GitHub Releases](https://github.com/Armindus/SUD-optimizer/releases/latest)** or **[sudweb.pt](https://sudweb.pt)**.
2. Run as **Administrator** (required for Registry policies, power schemes, Windows services, and repair tools).
3. **Requirements:** Windows 10 (1809+) or Windows 11 (64-bit). No .NET runtime installation is required for the self-contained single-file release.

> [!NOTE]
> **Windows SmartScreen & Smart App Control Notice:** Because SUD Optimizer is an independent open-source project without a paid code-signing certificate yet:
> - **Windows SmartScreen** may show *"Windows protected your PC"* on first run — click **More info → Run anyway** (or verify the SHA-256 checksum / build from source below).
> - **Windows 11 Smart App Control (SAC)** (enabled by default on clean Windows 11 installs) strictly blocks *all* unsigned third-party `.exe` binaries until Microsoft's cloud reputation approves the release or code-signing is added. You can verify or compile from source, and we are applying for open-source code signing.

---

## Building From Source

Requires **Windows 10/11** and the **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)**.

```powershell
git clone https://github.com/Armindus/SUD-optimizer.git
cd SUD-optimizer

# Restore & build (warnings treated as errors)
dotnet restore optimizerDuck.slnx
dotnet build optimizerDuck.slnx --configuration Release --no-restore

# Run the full xUnit v3 test suite (1,300+ tests)
dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -longRunning 30

# Publish a self-contained single-file portable executable (win-x64)
dotnet publish optimizerDuck/optimizerDuck.csproj -c Release -r win-x64 /p:PublishProfile=Single
```

---

## Credits & License (GNU GPL v3.0)

**SUD Optimizer** is developed by **SUDweb** ([sudweb.pt](https://sudweb.pt)) and licensed under the **[GNU General Public License v3.0](./LICENSE)**.

This project is a modular open-source fork built upon the foundation of **[`itsfatduck/optimizerDuck`](https://github.com/itsfatduck/optimizerDuck)** (v2.30.0) by **fatDuck**, keeping all new SUD Optimizer modules isolated under `optimizerDuck/SudModules/` while preserving all original copyright notices, license terms, and attributions in [THIRD-PARTY-NOTICES.md](./THIRD-PARTY-NOTICES.md).
