<div align="center">

# WardType

**English** · [简体中文](README.zh-CN.md)

**Modern Desktop Client & Auto-Type Utility for Bitwarden and Vaultwarden**

[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia_UI-11.2-8B5CF6)](https://avaloniaui.net/)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20macOS%20%7C%20Linux%20(Planned)-0EA5E9)](#️-cross-platform-roadmap)
[![Source License: Personal Use](https://img.shields.io/badge/Source%20License-Personal%20Use-10B981.svg)](LICENSE)

[Key Features](#-key-features) · [Screenshots](#-screenshots) · [Desktop Rule Protocol (`wardtype://`)](#-desktop-rule--sync-protocol-wardtype) · [Architecture & Security](#-architecture--security) · [System Requirements](#-system-requirements--architecture-support) · [Quick Start](#-quick-start) · [Build from Source](#-build--test-from-source)

</div>

---

## Overview

**WardType** is a lightweight, secure, zero-telemetry third-party desktop client and Auto-Type companion for **Bitwarden** (Official US / EU Cloud) and self-hosted **Vaultwarden** servers. Without modifying server protocols or interfering with official browser extensions, WardType adds native desktop **global Spotlight-style quick search, smart window matching, encrypted cross-device rule sync, and safe keystroke Auto-Type**.

---

## ✨ Key Features

**Free** supports one active vault, exact window rules, standard and single-field Auto-Type, manual sync, and all safety protections. **Pro** adds parallel vaults, regex rules, custom Auto-Type sequences, automatic TOTP handoff, and background sync. When WardType returns to Free, all saved account profiles stay visible and the first is marked **In Use**. You can sign out of or remove any saved account. Signing out keeps its position, and removing the first enables the next account. Connecting an additional account requires Pro. Existing Pro rules remain available after reactivation.

- **⚡ Spotlight-Grade Global Quick Access Panel & Centralized Shortcut Manager**
  - Press the global hotkey to capture the foreground window and input focus. The default is `Ctrl + Alt + Space` on Windows and `⌃⌘K` (Control + Command + K) on macOS. On the **Shortcuts** page, click a key combination to record a replacement. The page shows conflicts in the affected row and offers a reset to defaults.
  - Quick Access recommends entries based on the target app and window title. Use the following keys on the selected entry:
    - `Enter`: Run the selected fill mode
    - `Ctrl + Enter` / `⌘↩`: Run **Fill & Submit**, adding `Enter` if the sequence does not end with it already
    - `Ctrl + U` / `⌘U`, `Ctrl + P` / `⌘P`, `Ctrl + T` / `⌘T`: Type Username, Password, or live 2FA TOTP code individually
    - `Ctrl + Shift + C` / `⇧⌘C`: Securely copy a password (verifies and clears the clipboard after 30 seconds by default and excludes the copy from Windows clipboard history and cloud sync).
    - `Ctrl + B` / `⌘B`: Bind the captured window as a synced desktop rule for the selected entry
  - Set **Settings → Auto-Type → Default Fill Mode** to choose the initial mode each time Quick Access opens. WardType saves the setting locally and keeps it across restarts. Switching modes inside Quick Access applies only until it closes.
  - **Smart Fill (Rule Sequence)** runs the matched rule's custom keystrokes when available, otherwise the global default sequence. Pro supports customizing both. **Standard Fill** always types `Username → Tab → Password`. The single-field modes type only the selected field. All modes use the same entry recommendations.
  - **2FA Handoff**: Optionally copies the live TOTP verification code to clipboard automatically after autofilling a 2FA login.
  - After Auto-Type, a brief toast confirms that typing finished and indicates when the verification code was copied. The target app keeps keyboard focus.
- **🎯 Drag-to-Detect and Check Open Windows**
  - Press and drag the "Drag to Target Window" crosshair from the item inspector or rule editor. An outline shows which desktop window is under the cursor. Release to capture its attributes, and the outline flashes three times to confirm. Press **Esc** during the drag to cancel.
  - Click **Check Windows** below the match value to test an **Exact Match** or **Regular Expression** (Pro, with a 50 ms timeout) against open windows. The result shows the number of matches and flashes an outline around one matching window three times. **Advanced Options** shows the generated URI and optional custom keystroke sequence.
- **🔄 Zero-Intrusion Cross-Device Rule Sync (`wardtype://`)**
  - Stores desktop rules in Bitwarden's native `login.uris` with **`Never match` (`Never = 5`)**, syncing end-to-end across devices without polluting official browser extensions or mobile autofill.
  - **Dual-device edits** sync before an existing item or its desktop rules are updated. A sync that finished less than 60 seconds ago is reused instead of downloading the vault again; rule changes are merged into the freshly fetched item (other fields preserved) and retried once after a forced sync when another device wrote first. A revision conflict still stops a full-item edit.
- **📋 Custom Fields (`{FIELD:Name}`), Folders, Favorites & Silent Auto-Sync**
  - Inspect, reveal, securely copy, and edit Bitwarden custom fields directly; reference them inside custom Auto-Type sequences via `{FIELD:FieldName}` (ideal for enterprise ERP/VPN tenant codes or secondary PINs).
  - Filter logins by **All / ★ Favorites / With Rules** or Bitwarden **Folders**, with optional silent background auto-sync every 15/30/60 minutes while unlocked.
- **Vault Fast Mode on Windows**
  - Enabled by default on Windows. Each unlocked account reuses its own process over a preconnected private pipe, with no TCP listener. Locking, suspend, and exit end the worker. Turn it off under **Core CLI → Local Versions & Performance**. Connection failures use individual CLI commands.
  - Bitwarden CLI manages its own local vault files. An older CLI may require a fresh profile and a new sign-in after a downgrade.
- **🔐 Built-in Cross-Platform Quick PIN & Strict Unlock Policy**
  - Unlock in Quick Access with your master password or a built-in Quick PIN without losing focus on the target window. The PIN uses ASCII letters and digits with `PBKDF2-SHA256` (210,000 iterations) and `AES-256-GCM`. Three consecutive failures trigger local PIN cleanup. If cleanup fails, WardType reports it and disables Quick PIN. The optional encrypted credential store saves your server and account details, including the Client ID and Client Secret for API Key sign-in. WardType never saves your master password.
- **🛡️ Modern Desktop Framework Compatibility & Input Safety Guards**
  - Fully compatible with single-HWND frameworks (**Electron / Tauri / WPF / Qt / Avalonia**) for `Tab` focus transitions, with configurable per-character pacing to prevent dropped keystrokes.
  - Waits for modifier key release and re-verifies foreground window and focus before typing; **immediately aborts on any physical mouse click, `Esc`, or user keystroke**; detects Administrator (UIPI-isolated) windows and offers ephemeral copy or one-click elevated restart.
- **🧰 Built-in Live 2FA Panel, Password/Passphrase Generator, Semi.Avalonia Theme & Core Manager**
  - Unified **Semi.Avalonia** interface with instant **System / Light / Dark** switching, a live 30-second countdown RFC 6238 TOTP / Steam Guard viewer, a standalone cryptographic **Password & Passphrase Generator**, Windows silent-to-tray auto-start, single-instance wake-up on re-launch, and redacted diagnostic report export.
  - Built-in official Bitwarden CLI manager with optional HTTPS mirrors and automatic direct fallback. Checks ZIP size and SHA-256 on every download, and requires a Bitwarden publisher signature on Windows and macOS before running the downloaded CLI.
- **⬆️ Built-in Self-Updater & Multi-Version Changelog (About & Updates)**
  - Checks official GitHub Releases directly, with an optional silent startup check at most once per 24 hours. A configured mirror can accelerate package downloads.
  - Enforces file size and mandatory SHA-256 verification (`SHA256SUMS.txt` / GitHub digest) before atomic Windows `WardType.exe` replacement with `.bak` rollback and automatic relaunch, or opening verified `.dmg`/`.zip` packages on macOS. The changelog loads Markdown notes from GitHub Releases (trying the configured HTTPS mirror first, with retry on failure) and automatically displays the Chinese (`zh*`) or English section of bilingual notes to match the active UI language, falling back to the full body otherwise.
- **🌐 Extensible Single-Language Pack i18n (`WardTypeData/locales/*.json`)**
  - Defaults to your system language (`auto`) and includes **Simplified Chinese (`zh-CN`)**, **Traditional Chinese (`zh-TW`)**, **English (`en-US`)**, and **Japanese (`ja-JP`)**. Changing the language refreshes the main window and tray menu immediately. Reopen any existing dialogs to see the new language.
  - Built-in languages stay cleanly embedded inside `WardType.exe` with zero `WardTypeData/locales/` files created on startup; drop standalone JSON packs (e.g. `de-DE.json`, `fr-FR.json`, `ko-KR.json`, or partial overrides for built-in languages) into `WardTypeData/locales/` on demand and click **Reload Packs**.
  - In **Settings → Custom Language Packs**, click **Download More Languages** to open the language pack catalog in your browser when the build has a configured site.
  - Use the exported `en-US.json` as a starting point for translations. Keep English identifiers such as `vault.password` fixed and translate their values. See [Adding a Language Pack](CONTRIBUTING.md#adding-a-language-pack).

---

## 📸 Screenshots

### Master-Detail Vault Browser & Live Inspector
![WardType Main Window](docs/images/en/main-vault.png)

| Spotlight Global Quick Access Panel | Drag-to-Detect Rule Editor & Window Check |
| :---: | :---: |
| ![Quick Access Panel](docs/images/en/quick-access.png) | ![Rule Editor](docs/images/en/rule-editor.png) |

### About, SHA-256 Self-Updater & Release Changelog
![About and Updates](docs/images/en/about-updates.png)

---

## 📐 Desktop Rule & Sync Protocol (`wardtype://`)

WardType attaches one or more desktop rule URIs to existing Bitwarden login entries while keeping all original website URIs untouched.

### 1. URI Grammar

```text
wardtype://<platform>/<value>[?field=<field>&match=regex&seq=<custom-sequence>]
```

- **Platform (`<platform>`)**: `win` (Windows), `mac` (macOS), `linux` (Linux). Only rules matching the active OS are evaluated at runtime.
- **Readable Minimal Escaping**: Uses human-readable IRI-style minimal escaping so Unicode titles (such as CJK), regex patterns, and `{USERNAME}...` sequences stay directly readable and editable in Bitwarden / Vaultwarden Web Vault; only structural URI delimiters (`%`, `/`, `?`, `#`, `&`) and edge/control whitespace are percent-encoded, while remaining 100% compatible with fully percent-encoded URIs.
- **Field (`field`)**:
  - Windows: `exe` (executable filename, case-insensitive) and `title` (window title).
  - macOS: `bundle` (Bundle ID), `app` (application display name), and `title` (window title).
  - Linux: `exe`, `app`, and `title`.
  - Omitting `field` enables shorthand compatibility mode (tries exact match across available platform fields).
- **Match Mode (`match`)**: Defaults to exact match when omitted. Regular expressions **must explicitly specify `field` and `match=regex`**; invalid patterns or evaluations exceeding 50ms are safely skipped.
- **Custom Keystroke Sequence (`seq`, optional)**: Bind a dedicated sequence for multi-step or custom desktop logins. Supported tokens: `{USERNAME}`, `{PASSWORD}`, `{TOTP}`, `{FIELD:FieldName}`, `{TAB}`, `{SHIFT+TAB}`, `{ENTER}`, `{DELAY 500}`.

| Example URI | Description |
| :--- | :--- |
| `https://example.com/login` | Standard website URI preserved for Bitwarden browser extensions |
| `wardtype://win/example-client.exe?field=exe` | Exact match on Windows executable filename |
| `wardtype://mac/com.example.client?field=bundle` | Exact match on macOS Bundle ID |
| `wardtype://win/财务系统登录?field=title` | Exact match on Windows window title (UTF-8 readable directly in Web Vault) |
| `wardtype://win/^Finance.*?field=title&match=regex` | Regex match on Windows titles starting with `Finance` |
| `wardtype://win/steam.exe?field=exe&seq={USERNAME}{TAB}{PASSWORD}{ENTER}` | Matches `steam.exe` and submits with `Enter` after typing password |

### 2. Candidate Ranking & Browser Isolation

1. **Ranking Priority** (matching only adjusts recommendation order; user confirmation is always required before typing):
   `Remembered` (local EXE path pin) > `Exact · App Identity (EXE / Bundle ID)` > `Exact · App Display Name` > `Exact · Window Title` > `Regex Match` > `Remaining Entries (Favorites then Name)`.
2. **Match Badges**: Quick Access displays `Remembered`, `App Match`, or `Title Match` pills, plus a `Regex` pill for regex hits.
3. **Browser Isolation**: Common browser hosts (`chrome.exe`, `msedge.exe`, `firefox.exe`, `Safari`, etc.) represent the browser container rather than a specific site. WardType blocks app-identity matching on browsers so official Bitwarden browser extensions handle web domains cleanly.

---

## 🏗️ Architecture & Security

```mermaid
flowchart LR
    subgraph UI["Shared UI Layer (Avalonia 11 + Semi.Avalonia)"]
        Main["Main Window (Vault / Core CLI / Shortcuts / Settings / About)"]
        Picker["Quick Access Floating Panel"]
        RuleEd["Drag-to-Detect Rule Editor"]
    end

    subgraph Core["Cross-Platform Core (WardType.Core)"]
        Vault["IVault / BitwardenCliVault"]
        Engine["DesktopUriRule & CandidateRanker"]
        Crypto["TotpGenerator / QuickUnlockStore"]
        CoreMgr["CoreManager & AppUpdateManager (SHA-256 & Signatures)"]
    end

    subgraph OS["OS Integration Layer"]
        Win["Windows (Win32 / SendInput / WTS / Authenticode)"]
        Mac["macOS (NSWorkspace / Accessibility / CGEvent / Carbon / codesign)"]
        Linux["Linux (X11 / Wayland - Planned)"]
    end

    UI --> Core
    UI --> OS
    Vault -->|"Private Windows pipe / one-shot CLI"| BW["Official Bitwarden CLI"]
```

### Security Boundaries (see [SECURITY.md](SECURITY.md))
- **Zero Master Password Disk Persistence by Default**: Master passwords are passed exclusively to the local official Bitwarden CLI via scrubbed environment variables to obtain an in-memory session token. Sessions stay strictly in memory and are cleared (with active vault operations cancelled) upon locking or exiting, as well as according to your configured Auto-Lock policy (inactivity, OS lock screen/sleep, or runtime never-auto-lock which still requires unlocking after restart).
- **Focus Re-Verification & Abort Guard**: Follows a strict **Capture → Search → Confirm → Re-Verify & Type** loop, verifying HWND/PID/TID/focus before typing and aborting immediately upon physical mouse or keyboard intervention.
- **Supply-chain verification** keeps the same checks for direct and mirrored CLI downloads. WardType checks the archive size and SHA-256 digest, verifies the Bitwarden publisher signature on Windows (Authenticode) and macOS (`codesign`), then runs `--version` before activating the CLI.
- **Unified `WardTypeData/` Directory**. On Windows and portable builds, it is next to the executable. For macOS `.app` bundles it is at `~/Library/Application Support/WardType/WardTypeData`. It contains `settings.json`, `quick-pin.bin` when configured, downloaded CLI versions in `core/`, update staging in `updates/`, and optional language packs in `locales/`. Each account keeps its optional `credentials.bin` and CLI data in `accounts/<id>/credentials.bin` and `accounts/<id>/vault/`. Back up the whole directory. Moving it to another machine or OS user can require signing in and configuring Quick PIN again.

---

## 💻 System Requirements & Architecture Support

| OS | CPU Architecture | Minimum Version | Status & Notes |
| :--- | :--- | :--- | :--- |
| **Windows** | **x64 (AMD64)** | **[Windows versions supported by .NET 10](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md#windows)** | ✅ **Full Native Support** (Portable `portable.zip` & Self-Contained `standalone.zip`) |
| **Windows** | **ARM64** | **Windows 11 ARM64+** | ✅ **Native Client Support** (`win-arm64` native binary; official Bitwarden `bw.exe` runs seamlessly via Windows 11 Prism x64 emulation) |
| **Windows** | x86 (32-bit) / Win7 / Win8.1 | — | ❌ No WardType release for these platforms |
| **macOS** | **Apple Silicon (`arm64`)** | **macOS 15 Sequoia+** | ✅ **Full Native Support** (Self-contained `WardType.app` in a `.dmg`; native NSWorkspace, Accessibility, CGEvent, Carbon Hotkey & `codesign`) |
| **macOS** | **Intel (`x64`)** | **macOS 15 Sequoia+** | ✅ **Full Native Support** (Self-contained `WardType.app` in a `.dmg` built on GitHub Actions `macos-latest` with ad-hoc signing) |
| **Linux (X11)** | **x64 (`linux-x64`) & ARM64 (`linux-arm64`)** | Modern distros (glibc 2.35+ / Ubuntu 22.04+) | 🗓️ **Phase 3 Planned** (Native X11 window capture, Drag-to-Detect, XTest Auto-Type, `XGrabKey` hotkeys, D-Bus lock monitoring, plus Wayland `--quick-access` graceful fallback & `AppImage`/`.tar.gz` releases) |

---

## 🚀 Quick Start

1. **Launch**: On Windows, extract the release archive for your architecture and run `WardType.exe`. The portable build requires the [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0), and the standalone build includes it. Use `WardType.exe --tray` to start in the system tray. On macOS, open the DMG or extract the ZIP for your Mac and move `WardType.app` to Applications.
2. **Prepare Core CLI**: WardType requires the official **Bitwarden CLI OSS 2025.9.0 or newer**. Open **Core CLI** and click **Find Available Versions** to list up to 20 supported stable versions as they load. Choose a version to **Download & Activate**, or use **Browse local** to select an existing OSS executable. WardType checks the version and build before activation. An HTTPS mirror prefix such as `https://proxy.example.com/` can accelerate downloads, with automatic fallback to GitHub.
3. **Connect & Unlock**: Click **Connect Account** to open the native login form (supports Official US / EU Cloud and self-hosted Vaultwarden, **API Key + Master Password** and **Email + Master Password + 2FA**, running silently with no console pop-ups). You can encrypt and save the server and account details locally, including the Client Secret for API Key sign-in. Unlocking still requires your Master Password or Quick PIN.
4. **Bind & Auto-Type**:
   - Select a login in the main window, drag **Drag to Target Window** onto a desktop app, and confirm the rule in the editor to sync it.
   - Focus a login field and press **`Ctrl + Alt + Space`** on Windows or **`⌃⌘K`** on macOS. Confirm the entry and fill mode in Quick Access, then press **`Enter`** to type.

---

## 🛠️ Build & Test from Source

### Prerequisites
- A [Windows version supported by .NET 10](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md#windows) (`win-x64` & `win-arm64`) or macOS 15 Sequoia+ (`osx-arm64` & `osx-x64`)
- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

### One-Command Test & Publish

**Windows (PowerShell):**

```powershell
# Test and publish Windows x64 (AMD64) portable package
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1

# Build the Free app without WardType Pro
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Free -OutputDirectory bin\free

# Publish native Windows ARM64 package
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Runtime win-arm64 -OutputDirectory bin\arm64

# Add -SelfContained for a zero-prerequisite standalone executable
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Runtime win-x64 -SelfContained
```

**macOS (Terminal — builds `WardType.app`, `.zip`, and `.dmg` with Retina `.icns`):**

```bash
# Auto-detect host arch (Apple Silicon osx-arm64 or Intel osx-x64), test & package .app / .dmg / .zip
./packaging/macos/build-macos.sh

# Explicitly cross-package Apple Silicon or Intel
./packaging/macos/build-macos.sh --runtime osx-arm64 --output dist/macos
./packaging/macos/build-macos.sh --runtime osx-x64 --output dist/macos

# Build the Free app without WardType Pro
EnableWardTypePro=false ./packaging/macos/build-macos.sh
```

GitHub Releases provide two macOS DMGs, named `WardType-<tag>-macos-arm64.dmg` for Apple Silicon and `WardType-<tag>-macos-x64.dmg` for Intel. Manual GitHub Actions preview builds also package macOS as DMGs. To skip ZIP generation in a local build, pass `--no-zip`.

The Windows script runs the full test suite, including headless UI tests, before publishing `WardType.exe` and its ZIP archive. The macOS script runs the cross-platform test suite before packaging `WardType.app`.

To run the test suite only:

```bash
dotnet test WardType.sln --configuration Release
```

The Free app also builds with `src/WardType.Pro/` absent. A build including Pro starts in Free mode until a valid key is entered in **About & Updates**. Release builds enable verification by setting the MSBuild properties or environment variables `WardTypeProPublicKey` (Base64 DER ECDSA P-256 SPKI) and `WardTypeReleaseDateUtc` (`yyyy-MM-dd`, the fixed UTC release date). Keep the signing private key with the issuer. Activation keys use `WT1.<base64url JSON payload>.<base64url signature>`, signed over the raw UTF-8 payload with ECDSA P-256/SHA-256 in IEEE P1363 format. The verifier compares the release date with the signed `updatesUntil` date, so releases covered by the purchase remain usable over time.

In **About & Updates → WardType Pro**, **Get an Activation Key** appears when the build configures an HTTPS request page. Use **Copy Machine Code** when the issuer asks for it. The code is derived locally, and opening the request page sends no machine code. A signed `machineCode` field binds a key to that device. Existing keys without the field remain portable. After activation, expand **Replace Activation Key** to access the activation form again. **Deactivate on This Device** is in the Pro card header.

The issuer can sign a request offline with a P-256 private PEM kept outside the repository:

```shell
dotnet run --project src/WardType.Pro/Issuer -- public-key /path/to/private.pem
dotnet run --project src/WardType.Pro/Issuer -- issue /path/to/private.pem <WTM1-machine-code> <yyyy-MM-dd> WardType-Pro.lic
```

Use the first command's output for `WardTypeProPublicKey` and send the resulting `.lic` from the second command to the requester.

Configure the following under **Settings → Environments → release**. Use **Environment variables** and **Environment secrets** as marked below. Pushing a `v*` tag builds and publishes a release. Pull requests into `main` run the Windows and macOS test matrix. Direct pushes to `main` do not trigger the workflow. Move any existing variables with the same names from repository or organization scope into this environment so those values do not override the release settings or fill in omitted options. If the environment restricts deployment refs, allow `v*` tags.

| Environment variable / secret | Value |
| --- | --- |
| `WARDTYPE_UPDATE_REPOSITORY` | WardType GitHub repository, for example `your-org/wardtype-releases`. Required for tag releases. |
| `WARDTYPE_PRO_PUBLIC_KEY` *(Environment secret)* | Base64 P-256 public key from the issuer. Required for tag releases. |
| `WARDTYPE_PRO_REQUEST_URL` | Optional HTTPS activation request page. The app also uses the same site's `/locales` page for language pack downloads. Leaving it blank hides both links. |
| `GEMINI_CHANGELOG_MODELS` | Optional comma-separated Gemini model fallback order for release notes. Defaults to `gemini-4-hydrogen,gemini-3.8-flash`. |
| `GEMINI_API_KEY` *(Environment secret)* | Optional Google AI Studio API key for bilingual release notes. Tag releases try `GEMINI_CHANGELOG_MODELS`, then fall back to Conventional Commits when Gemini is unavailable. |

`WARDTYPE_UPDATE_REPOSITORY` accepts `owner/repo` or the full HTTPS GitHub repository URL. The workflow validates the public key, derives the UTC release date from the tag, and publishes it in `wardtype-release-date.txt` for the updater's Pro entitlement check. To rewrite notes for an existing release without rebuilding, run the manual **Regenerate Release Notes** workflow. For local builds, use the MSBuild properties or environment variables `WardTypeUpdateRepository` and `WardTypeProRequestUrl`. Builds without an update repository display a configuration message in **About & Updates**. Bitwarden CLI OSS downloads always use the official `bitwarden/clients` repository.

### Repository Structure

```text
├── .github/workflows/            # GitHub Actions CI/release, manual preview packaging & release-notes regeneration
├── .github/scripts/              # Bilingual Gemini + Conventional Commits release-note generator and unit tests
├── docs/images/                  # Rendered UI screenshots for README
├── packaging/macos/              # macOS .app bundle packager (build-macos.sh, Info.plist.template, 1024px brand PNG)
├── src/
│   ├── WardType.Core/           # Platform-independent core (Vault, URI rules, Ranker, TOTP, Security, i18n, CoreManager)
│   ├── WardType.App/            # Free desktop app, Avalonia controls and platform integration
│   └── WardType.Pro/            # Commercial edition integration and offline license verification
├── tests/
│   └── WardType.Tests/          # xUnit unit tests, dual-device sync simulation & Headless UI render verification
├── Directory.Build.props         # Shared build properties and version metadata
├── SECURITY.md                   # Security architecture & vulnerability disclosure policy
├── CONTRIBUTING.md               # Contribution & single-language pack translation guide
├── WardType.sln                 # .NET solution file
└── build.ps1                     # Automated Windows test and single-file release build script
```

---

## 🗺️ Cross-Platform Roadmap

| Phase | Platform | Status & Milestones |
| :--- | :--- | :--- |
| **Phase 1** | **Windows** | **Implemented** — Modern Avalonia Master-Detail shell (Light/Dark), Spotlight Quick Access, Drag-to-Detect window probing (including UWP unwrapping), `wardtype://` exact & regex sync, dual-device merge & conflict guard, custom fields (`{FIELD:Name}`), folders & auto-sync, standalone Password/Passphrase Generator, interactive hotkey recorder, built-in Quick PIN, and single-language pack i18n (x64 & ARM64). |
| **Phase 2** | **macOS** | **Implemented** — Native `NSWorkspace` / `NSRunningApplication` (Bundle ID, App Name, native app icon PNG & focus restoration), Accessibility API (`AXUIElement`) focused window title reading & one-click permission guidance, `CGWindowListCopyWindowInfo` Drag-to-Detect cursor probing, `CGEvent` Unicode Auto-Type with live physical-interruption abort guard, Carbon `RegisterEventHotKey` global shortcuts, `CGSession` screen-lock & sleep auto-lock, `codesign` CLI verification, and automated DMG releases for Apple Silicon (`macos-arm64`) & Intel (`macos-x64`). |
| **Phase 3** | **Linux — X11 (`x64` & `arm64`)** | **Planned** — Full native X11 platform layer (`libX11` / `libXtst` window capture, Drag-to-Detect, Unicode-safe XTest injection with user-interruption guard, `XGrabKey` global shortcuts, D-Bus screen-lock/sleep monitoring), Wayland graceful fallback (`--quick-access` + ephemeral copy), and automated `AppImage` / `.tar.gz` builds for `linux-x64` & `linux-arm64`. |

---

## 📚 References & Acknowledgments

- [Bitwarden URI Match Detection](https://bitwarden.com/help/uri-match-detection/) & [Bitwarden Official CLI](https://bitwarden.com/help/cli/)
- [Keyguard](https://github.com/AChep/keyguard-app) — Inspiration for desktop quick-search UX, target window capture, and live user-interruption abort guards

## 📄 License

WardType's source is available for review. The [WardType Personal Use License](LICENSE) permits building, modifying and running the Free app for personal, noncommercial use. Commercial use and redistribution of the source or binary, including renamed builds, require separate permission.

The `src/WardType.Pro/` directory and the Pro components in official builds are covered by the [WardType Pro Commercial License](src/WardType.Pro/LICENSE-COMMERCIAL). A Pro purchase grants use of covered official builds under its purchase terms.

Open **About & Updates → Third-Party Licenses** for links to the dependencies' official licenses; the full notice texts are embedded in the app and readable there.

Bitwarden® is a registered trademark of Bitwarden Inc. WardType is an independent project with no affiliation to Bitwarden Inc.
