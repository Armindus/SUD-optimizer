# Privacy Policy — SUD Optimizer

**Last Updated:** December 21, 2026

> [!TIP]
> **TL;DR: SUD Optimizer does not collect, track, or transmit your personal data. Everything runs locally on your machine.**

---

## Our Commitment

**SUD Optimizer respects your privacy. Period.**

We believe Windows diagnostics and optimization tools should improve your PC without collecting telemetry or personal information. This Privacy Policy explains what information is (and is not) handled by **SUD Optimizer** ([Armindus/SUD-optimizer](https://github.com/Armindus/SUD-optimizer) · [sudweb.pt](https://sudweb.pt)).

---

## What We Do NOT Collect

Under normal operation, SUD Optimizer does **not collect, store remotely, or transmit** any of the following:

| Category | Status |
|---|---|
| **Personal Information** | Not collected |
| **Telemetry** | None |
| **Analytics / Tracking** | None |
| **Advertisements** | None |
| **Crash Reports** | Not transmitted |
| **Usage Statistics** | Not collected |
| **Hardware IDs / Serial Numbers** | Not transmitted |
| **Cookies / Third-Party Trackers** | None |

---

## What Happens Locally on Your Machine

SUD Optimizer runs **locally** on your Windows system:
- Optimizations, diagnostic snapshots (`%LocalAppData%\optimizerDuck\Sessions\`), and reversible undo baselines (`%LocalAppData%\optimizerDuck\Revert\`) are stored **strictly locally** on your PC.
- Exported HTML and Markdown diagnostic reports are **100% offline** (inline CSS, embedded Base64 logo, zero external CDNs or tracking pixels).

### Optional Network Features (User-Initiated Only)
Certain optional features intentionally contact external endpoints only when needed or triggered by you:
- **Update Check:** queries the public GitHub Releases API (`api.github.com/repos/Armindus/SUD-optimizer/releases/latest`) to check whether a newer version is available.
- **Network Diagnostics & Speed/Bufferbloat Test:** sends ICMP/DNS probes (e.g., `1.1.1.1`, `8.8.8.8`, `9.9.9.9`) and speed-test requests only when you run network diagnostics.
- **Winget Installer & Upgrader:** invokes Microsoft's official `winget.exe` when you scan for upgrades or install/update packages.

---

## Open-Source Transparency

All source code is publicly auditable under the GNU GPL v3.0 license at https://github.com/Armindus/SUD-optimizer.

---

## Third-Party Platforms

External websites linked from the application are governed by their own privacy policies:
- **GitHub:** downloading releases or opening issues is subject to GitHub's Privacy Policy.
- **SUDweb (`sudweb.pt`):** visiting the project website is subject to the policies published on `sudweb.pt`.

---

## Contact

For privacy-related questions:
- **Email:** geral@sudweb.pt
- **GitHub Issues:** https://github.com/Armindus/SUD-optimizer/issues
- **Website:** https://sudweb.pt
