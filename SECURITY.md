# Security Policy & Architecture

**WardType** is a security-sensitive credential manager and Auto-Type client. This document outlines the security guarantees, local cryptography boundaries, and responsible vulnerability disclosure process.

## Security Guarantees & Design Boundaries

1. **Zero Master Password Disk Persistence (Opt-in Credentials Separated)**
   - Your Bitwarden Master Password is never logged or written to disk during normal Master Password or Quick PIN unlock flows. It is passed strictly via scrubbed environment variables directly to the local official Bitwarden CLI (`bw`) to obtain an in-memory session key.
   - Optional local saved credentials (`WardTypeData/credentials.bin`) and built-in Quick PIN session wrappers (`WardTypeData/quick-pin.bin`) are opt-in and protected with:
     - **AES-256-GCM** + **PBKDF2-SHA256 (210,000 iterations)** for Quick PIN. After three consecutive failed attempts, WardType clears the local PIN data. If cleanup fails, WardType disables Quick PIN and reports the failure.
     - **Windows DPAPI** (`ProtectedData`, `DataProtectionScope.CurrentUser` with WardType-specific entropy) on Windows, and **machine + OS-user bound HKDF-SHA256 + AES-256-GCM** with strict `0600` owner-only permissions on macOS / Linux
   - All local secrets, settings, CLI cores, update packages, and caches stay strictly inside a single unified `WardTypeData/` directory (alongside `WardType.exe` on Windows, or `~/Library/Application Support/WardType/WardTypeData` when running inside a macOS `WardType.app` bundle: `WardTypeData/settings.json`, `WardTypeData/credentials.bin`, `WardTypeData/quick-pin.bin`, `WardTypeData/vault/`, `WardTypeData/core/`, `WardTypeData/updates/`, optional `WardTypeData/locales/`) with **zero telemetry or third-party analytics**.

2. **Supply-Chain Verification for Bitwarden CLI (`bw`) & Self-Updates**
   - Every downloaded CLI archive and WardType self-update package is restricted to official GitHub Releases HTTPS URLs (with sanitized filenames rejecting path traversal) and checked against expected byte length and **SHA-256 digest** before extraction.
   - Direct and mirrored CLI downloads on Windows and macOS must pass OS code signature verification (**Windows Authenticode** and **macOS `codesign`**) for the Bitwarden publisher. WardType runs the downloaded executable to verify its version against the release tag only after signature verification succeeds.

3. **Auto-Type Execution Safeguards**
   - **Four-step closed loop**: Capture target window -> Match & wait for user confirmation -> Re-verify foreground window HWND, PID/TID, and input focus -> Execute typing.
   - **Real-time Abort**: Any physical mouse click, `Esc` key, or user keystroke during injection immediately aborts typing.
   - **UIPI Isolation**: Non-elevated WardType refuses to bypass Windows UIPI blindly and notifies users when a target window runs as Administrator (with a choice of ephemeral clipboard copy or explicit user-initiated elevated restart).
   - **Browser Isolation**: Browser host executables (e.g. `chrome.exe`, `msedge.exe`, `firefox.exe`) never match app-identity Auto-Type rules so browser extension domain matching remains authoritative.

4. **Desktop Rule Sync Privacy (`wardtype://` with `match = 5`)**
   - Desktop matching rules are stored inside standard Bitwarden `login.uris` entries with Bitwarden's native **`Never` (`match = 5`)** match mode so they encrypt/sync seamlessly via Bitwarden/Vaultwarden without affecting official browser or mobile autofill.

## Reporting a Vulnerability

Please **do not open public GitHub issues** for suspected security vulnerabilities involving credential leakage, cryptography flaws, or privilege/UIPI bypasses.

Instead, please contact the maintainers privately via **GitHub Security Advisories** (`Security` -> `Advisories` -> `Report a vulnerability`) and include:
- WardType version and OS version (you can use **Settings -> Copy Redacted Diagnostics**)
- Reproduction steps and impact assessment

We aim to acknowledge reports within 48 hours and provide a coordinated fix and release advisory as quickly as possible.
