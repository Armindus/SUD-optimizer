<div align="center">

<a href="https://github.com/Armindus/SUD-optimizer"><img src="./.github/assets/sud-optimizer-banner.png" alt="SUD Optimizer by SUDweb" width="680" /></a>

# Contributing to SUD Optimizer

[Getting Started](#getting-started) • [Architecture](#architecture) • [Engineering Rules](#engineering-rules) • [Testing](#testing) • [Pull Requests](#pull-requests) • [License](#license)

</div>

---

## Introduction

Thank you for your interest in contributing to **SUD Optimizer** — a free, open-source, reversible Windows 10 & 11 optimization, diagnostics, NVIDIA GPU tuning, network analysis, and maintenance suite built by **[SUDweb](https://sudweb.pt)** on top of [`itsfatduck/optimizerDuck`](https://github.com/itsfatduck/optimizerDuck) under the **GNU GPL v3.0** license.

Ways you can help:
- **Report bugs** with Windows build number, reproduction steps, and logs via [GitHub Issues](https://github.com/Armindus/SUD-optimizer/issues)
- **Suggest measurable improvements** (no placebo tweaks — every suggestion should have a verifiable metric or documented Windows behavior)
- **Contribute code** to isolated `SudModules/` features, core optimizations, customize settings, or UI polish
- **Improve documentation & tests**

---

## Getting Started

### Prerequisites

| Requirement | Notes |
|---|---|
| **Windows 10 / 11 (x64 or ARM64)** | Windows-only WPF application |
| **.NET 10 SDK** | Download from [dotnet.microsoft.com](https://dotnet.microsoft.com/download/dotnet/10.0) |
| **Git** | Version control |
| **IDE** | Visual Studio 2022/2026, JetBrains Rider, or VS Code with C# Dev Kit |

### Fork, Clone & Build

```powershell
# Fork https://github.com/Armindus/SUD-optimizer on GitHub, then clone your fork
git clone https://github.com/<your-username>/SUD-optimizer.git
cd SUD-optimizer

# Add the main repository as upstream
git remote add upstream https://github.com/Armindus/SUD-optimizer.git

# Create a feature branch (never commit directly to master)
git checkout -b feat/your-feature-name

# Restore & build (warnings are treated as errors)
dotnet restore optimizerDuck.slnx
dotnet build optimizerDuck.slnx --configuration Release --no-restore

# Run the full xUnit v3 test suite (1,300+ tests)
dotnet run --project optimizerDuck.Test/optimizerDuck.Test.csproj --configuration Release --no-build -- -longRunning 30

# Run the app locally (requires an elevated Administrator shell)
dotnet run --project optimizerDuck/optimizerDuck.csproj
```

### Publishing a Portable Single-File Build

```powershell
dotnet publish optimizerDuck/optimizerDuck.csproj -c Release -r win-x64 /p:PublishProfile=Single
```

---

## Architecture

SUD Optimizer keeps all new SUDweb modules cleanly isolated under `optimizerDuck/SudModules/` so upstream `optimizerDuck` updates remain straightforward:

```text
optimizerDuck.slnx
├── optimizerDuck/
│   ├── SudModules/                 # Modular SUD Optimizer extensions
│   │   ├── Diagnostics/            # Auto-scan, 0-100 score, Before/After sessions, Visual App Shield, CPU Radar, offline HTML/MD exporter
│   │   ├── Nvidia/                 # nvidia-smi telemetry, native NVDRS per-game profiles, G-Sync (Hz-4) wizard, Shader Cache cleaner
│   │   ├── Network/                # Double NAT/CGNAT, zero-drop DNS benchmark/switcher, Speed & Bufferbloat, Wi-Fi/USB, LAN scanner
│   │   └── Maintenance/            # SUD Ultimate power plan, DISM/SFC/WU/Net repair toolbox, WU Security-Only, Winget manager
│   ├── Domain/                     # Upstream core optimizations, customize settings, conditions, revert steps
│   ├── Services/                   # Core Windows providers (Registry, Services, Tasks, PowerPlan, OperationRunner, RevertManager)
│   ├── UI/                         # Main shell, pages, ViewModels, Fluent 2 styles
│   └── Assets/Sud/                 # SUDweb shield-bolt icon, emblem, embedded offline report logo
└── optimizerDuck.Test/             # xUnit v3 tests (matching SudModules/ and core structure)
```

---

## Engineering Rules

1. **Zero placebo tweaks:** Every optimization, diagnostic rule, or policy must be verifiable against official Microsoft documentation or live hardware/OS measurements (e.g., refuse Windows Update deferral GPO writes on Windows Home where Windows ignores them).
2. **Reversible by design:** Persist atomic first-write-wins undo baselines under `%LocalAppData%\optimizerDuck\Revert\` (or via `OperationRunner` / `RevertManager`) before mutating system state, and verify restoration before clearing undo files.
3. **Zero remote script execution:** Never invoke `irm | iex` or shell-interpolated strings. Pass external tool arguments exclusively through `ProcessStartInfo.ArgumentList` with strict input validation.
4. **Upstream isolation:** Keep new features under `optimizerDuck/SudModules/` and keep edits to upstream core files minimal. Do not add new NuGet dependencies or orphan `.resx` keys without discussion.
5. **Code style & warnings:** Both projects enforce `.editorconfig` (4 spaces, LF, file-scoped namespaces, `_camelCase` fields, `CancellationToken` last on `*Async`) with `TreatWarningsAsErrors=true`.

---

## Testing

- **Test framework:** xUnit v3 (`Microsoft.Testing.Platform`).
- **Safety:** Never mutate host `HKLM` policies, Windows services, or power schemes in unit tests. Use hand-written test doubles, isolated temp directories, and temporary `HKCU\Software\TestOptimizerDuck*` subkeys cleaned up in `Dispose()`.
- **WPF tests:** Run UI element tests on a background STA thread (`IsBackground = true`) and shut down the `Dispatcher` cleanly (`BeginInvokeShutdown`) — never construct `new Application()` in tests.
- **Validation suites:** Ensure `OptimizationValidationTests`, `LanguageManagerTests`, `DependencyInjectionTests`, and `ThemeAccentContrastTests` remain 100% green.

---

## Pull Requests

1. Open an [Issue](https://github.com/Armindus/SUD-optimizer/issues) first for large features or architectural changes.
2. Keep PRs focused, clean, and accompanied by unit tests covering both success and failure/edge paths.
3. Confirm `dotnet build --configuration Release` produces **0 warnings / 0 errors** and the full CI suite passes (`-longRunning 30`).
4. Never commit secrets, personal machine paths, or unredacted screenshots containing hostnames, SSIDs, or public IPs.

---

## Code of Conduct & License

Participation in this repository is governed by our [Code of Conduct](./.github/CODE_OF_CONDUCT.md).

By contributing to **SUD Optimizer**, you agree that your contributions will be licensed under the **[GNU General Public License v3.0](./LICENSE)**.
