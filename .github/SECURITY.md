# Security Policy — SUD Optimizer

We take the security of **SUD Optimizer** and its users seriously. Because SUD Optimizer operates with elevated Administrator permissions to modify Windows settings, services, Registry policies, and repair tools, maintaining a safe and transparent codebase is a top priority.

## Supported Versions

Currently, only the latest release of **SUD Optimizer** receives security fixes and updates.

| Version | Supported | Description |
| ------- | --------- | ----------- |
| **Latest Release** | ✅ | Receives security fixes and updates. |
| **Older Versions** | ❌ | No longer supported. Please update to the latest release. |

## Reporting a Vulnerability

**Please do not open a public issue for security-related vulnerabilities.**

If you discover a security issue in SUD Optimizer, please disclose it privately through GitHub Security Advisories:

1. Go to the [SUD Optimizer GitHub Repository](https://github.com/Armindus/SUD-optimizer).
2. Open the **Security** tab.
3. Click **Advisories** → **Report a vulnerability**.
4. Provide a clear description and reproduction steps.

## Scope

This security policy covers:
- The **SUD Optimizer** desktop application and modular extensions in `Armindus/SUD-optimizer`.

It does not cover:
- Third-party libraries or external tools (`winget`, Windows system binaries, GPU drivers), which should be reported to their respective maintainers.
- Upstream-only issues in `itsfatduck/optimizerDuck` that do not affect SUD Optimizer.
