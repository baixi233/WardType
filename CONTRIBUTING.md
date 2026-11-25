# 参与贡献 (Contributing to WardType)

感谢关注并为 **WardType** 做出贡献！本项目致力于为 Bitwarden 与自托管 Vaultwarden 用户提供轻量、安全、桌面端 Auto-Type 能力。

## 开发环境要求

- **.NET 10.0 SDK**（`10.0.100` 或更新的 10.0 版本）
- 支持的操作系统：
  - **[.NET 10 支持的 Windows 版本](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md#windows)**（`win-x64`），ARM64 构建使用 Windows 11 ARM64（`win-arm64`）
  - **macOS 15 Sequoia+ (`osx-arm64` & `osx-x64`)**：完整原生平台特性与 `.app`/`.dmg` 打包流水线已就绪
  - **Linux (`x64` & `arm64`)**：核心库与共享 UI 已可在 CI 下编译运行，原生 X11 平台层规划于 Phase 3

## 工程结构说明

- `src/WardType.Core`：**零 UI 依赖的核心类库**。包含 `IVault` 抽象、`BitwardenCliVault`（Bitwarden CLI 进程管理与回退）、`DesktopUriRule` 协议编解码器、`CandidateRanker` 排序引擎、`AutoTypeSequence` 序列编译器、`TotpGenerator`、`PasswordGenerator`、`QuickUnlockStore`、`SavedCredentialStore`、`ShortcutRegistry`、`CoreManager` 以及 `AppUpdateManager`（SHA-256 自更新与 Changelog 解析）。
- `src/WardType.App`：**Avalonia 11 + Semi.Avalonia 桌面客户端与系统集成层**。
  - `Platform/`：按操作系统隔离窗口探测、全局快捷键、输入注入、锁屏监控、数字签名核验（`Platform/Windows/`、`Platform/MacOS/`）与剪贴板定时自动清理守护（`Platform/ClipboardGuard.cs`）。
  - `Services/`：应用级状态协调（`AppController`）、快捷键与自动更新调度。
  - `Views/` & `UI/`：主从式保管库界面、Spotlight 快捷填充面板、拖动窗口规则编辑器、关于与更新页及统一 Semi.Avalonia 组件工具集（`UiKit.cs`）。
- `tests/WardType.Tests`：**xUnit 单元测试、双设备并发同步测试、自更新安全校验测试与 Avalonia Headless Skia 界面渲染测试**。

## 本地构建与测试

```powershell
# Windows：运行全套单元测试 + 无头 UI 渲染测试，并生成单文件可执行程序 bin/WardType.exe
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1

# 仅执行测试
dotnet test WardType.sln -c Release
```

```bash
# macOS：测试并打包 WardType.app / .dmg / .zip
./packaging/macos/build-macos.sh
```

## 代码与安全规范

1. **敏感数据最小化驻留**：主密码绝不落盘；内存中的密码数组或解密明文缓冲区在使用完毕后应立即通过 `Array.Clear` 或 `CryptographicOperations.ZeroMemory` 擦除。
2. **输入注入安全防线**：任何平台输入注入实现必须保留「修饰键释放等待」「目标窗口与焦点二次复核」以及「物理键鼠干预实时中止」三道防线。
3. **测试覆盖**：修改 `wardtype://` URI 解析、候选排序优先级、并发同步合并或核心下载校验逻辑时，请在 `WardType.Tests` 中补充对应的回归测试用例。

## 贡献单语言包 (Adding a Language Pack)

WardType 采用独立的单语言 JSON 包机制（位于可执行文件同级 `WardTypeData/locales/` 目录）：

1. 运行软件后，在「偏好设置 → 界面语言」中点击 **「导出参考模板」** 与 **「打开语言包目录」**，复制一份 `en-US.json` 或 `zh-CN.json`，重命名为目标语言的 BCP-47 代码（例如 `ko-KR.json`、`de-DE.json`、`fr-FR.json`）。
2. 更新 JSON 顶部的 `"code"` 与 `"name"` 字段，并翻译 `"translations"` 字典中的词条。
3. 欢迎将你翻译完成的单语言包 JSON、功能优化或 Bug 修复通过 Pull Request 提交给我们！请同时参阅 [SECURITY.md](SECURITY.md) 了解安全规范。
