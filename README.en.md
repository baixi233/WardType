<div align="center">

# WardType

[简体中文](README.md) · **English**

**Modern Desktop Client & Auto-Type Utility for Bitwarden and Vaultwarden**

[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia_UI-11.2-8B5CF6)](https://avaloniaui.net/)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20macOS%20(Planned)%20%7C%20Linux%20(Planned)-0EA5E9)](#cross-platform-roadmap)
[![Source License: Personal Use](https://img.shields.io/badge/Source%20License-Personal%20Use-10B981.svg)](LICENSE)

</div>

---

## Overview

**WardType** is a lightweight, zero-telemetry desktop companion for **Bitwarden** (Official US / EU Cloud) and self-hosted **Vaultwarden** instances. Without modifying server protocols or interfering with official browser extensions, WardType delivers fast **global Spotlight-style Quick Access search, smart desktop window matching, encrypted cross-device `wardtype://` rule sync, and safe keystroke Auto-Type**.

## ✨ Key Features

- **⚡ Spotlight-Grade Global Quick Access (`Ctrl + Alt + Space`)**
  - Captures foreground app icon, EXE name, window title, and focused control in milliseconds.
  - Pure keyboard workflow: `Enter` (Smart Fill), `Ctrl + Enter` (Fill & Submit), `Ctrl + U` (Username), `Ctrl + P` (Password), `Ctrl + T` (TOTP), `Ctrl + Shift + C` (Ephemeral Copy), `Ctrl + B` (Bind Window Rule).
  - **2FA Handoff**: Optionally copies the live TOTP verification code to clipboard automatically after filling a 2FA login.
- **🎯 Drag-to-Detect Window Crosshair & Live Regex Preview**
  - Drag the crosshair onto any desktop window to inspect its executable/title and test Exact or Regex rules (with 50ms ReDoS timeout protection) in real time.
- **🔄 Zero-Intrusion Encrypted Rule Sync (`wardtype://` with `match = 5`)**
  - Stores desktop rules in Bitwarden's native `login.uris` with **`Never match` (`5`)**, syncing across devices without polluting browser autofill.
  - Dual-device concurrency guard safely merges rule edits onto latest cloud revisions and aborts full overwrites on conflict.
- **📋 Custom Fields (`{FIELD:Name}`), Folders, Favorites & Auto-Sync**
  - View, reveal, copy, and edit Bitwarden custom fields directly; reference them in custom Auto-Type sequences via `{FIELD:FieldName}`.
  - Filter logins by **All / Favorites / With Rules** or Bitwarden **Folders**, with optional silent background auto-sync.
- **🔐 Built-in Quick PIN, Saved Credentials & Portable Storage**
  - Cross-platform built-in Quick PIN (`PBKDF2-SHA256` 210k + `AES-256-GCM`, automatically wiped after 3 wrong attempts) and Master Password / encrypted saved-credential unlock without OS biometric lock-in.
  - Portable green storage: `settings.json`, `core/`, `vault/`, `locales/` live directly alongside `WardType.exe`.
- **🎨 Light / Dark Mode, i18n Single-Language Packs & Password Generator**
  - Built-in **System / Light / Dark** appearance theme switching.
  - Standalone Password & Passphrase Generator accessible from the left rail.
  - Single-language JSON packs (`zh-CN`, `zh-TW`, `en-US`, `ja-JP`) in `locales/` with live hot-reload and one-folder drop-in translation support.

## 💻 System Requirements & Architecture Support

| OS | Architecture | Minimum Version | Status & Notes |
| :--- | :--- | :--- | :--- |
| **Windows** | **x64 (AMD64)** | **[Windows versions supported by .NET 10](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md#windows)** | ✅ **Full Native Support** (Portable & Self-Contained packages) |
| **Windows** | **ARM64** | **Windows 11 ARM64+** | ✅ **Native `win-arm64` Support** (Official Bitwarden `bw.exe` runs seamlessly via Windows 11 Prism x64 emulation) |
| **Windows** | x86 (32-bit) / Win7 / Win8.1 | — | ❌ No WardType release for these platforms |
| **macOS** | Apple Silicon (`arm64`) / Intel (`x64`) | macOS 15 Sequoia+ | 🗓️ **Phase 2 Planned** (Core & UI built/tested on `macos-latest` CI; `.app` bundle release will follow native Accessibility integration) |
| **Linux** | `x64` / `arm64` | Modern distros (glibc 2.31+) | 🗓️ **Phase 3 Planned** (Core & UI verified on `ubuntu-latest` CI) |

## 🛠️ Build & Test from Source

```powershell
# Run xUnit + Avalonia Headless UI tests and publish Windows x64 portable package
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1

# Publish native Windows ARM64 package
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Runtime win-arm64 -OutputDirectory bin\arm64

# Add -SelfContained for a zero-prerequisite standalone executable
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Runtime win-x64 -SelfContained
```

## 🔒 Security & Contributing

- Read [SECURITY.md](SECURITY.md) for local cryptography details and responsible vulnerability reporting.
- Read [CONTRIBUTING.md](CONTRIBUTING.md) for architecture notes and how to contribute new single-language packs.
- Source available under the [WardType Personal Use License](LICENSE).
