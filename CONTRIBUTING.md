# 参与贡献 (Contributing to WardType)

感谢关注并为 **WardType** 做出贡献！本项目为 Bitwarden 与自托管 Vaultwarden 用户提供桌面端 Auto-Type 和保管库管理功能。

## 开发环境要求

- **.NET 10.0 SDK**（`10.0.100` 或更新的 10.0 版本）
- 支持的操作系统：
  - **[.NET 10 支持的 Windows 版本](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md#windows)**（`win-x64`），ARM64 构建使用 Windows 11 ARM64（`win-arm64`）
  - **macOS 15 Sequoia+ (`osx-arm64` & `osx-x64`)**：完整原生平台特性与 `.app`/`.dmg` 打包流水线已就绪
  - **Linux (`x64` & `arm64`)**：Avalonia 桌面壳代码可编译，但未在 CI 中构建或测试；原生 X11 平台层规划于 Phase 3

## 工程结构说明

- `src/WardType.Core`：**零 UI 依赖的核心类库**，适用 [WardType 个人使用许可](LICENSE)。包含 `IVault` 抽象、`BitwardenCliVault`（按次调用 CLI，Windows 极速模式使用仅当前用户可访问的私有命名管道）、桌面规则解析、候选排序、Auto-Type 序列编译、TOTP、保管库配置和更新校验。
- `src/WardType.App`：**Avalonia 11 + Semi.Avalonia 桌面客户端与系统集成层**。
  - `Platform/`：按操作系统隔离窗口探测、全局快捷键、输入注入、锁屏监控、数字签名核验（`Platform/Windows/`、`Platform/MacOS/`）与剪贴板定时自动清理守护（`Platform/ClipboardGuard.cs`）。
  - `Services/`：应用级状态协调（`AppController`）、快捷键与自动更新调度。
  - `Views/` & `UI/`：主从式保管库界面、Spotlight 快捷填充面板、拖动窗口规则编辑器、关于与更新页及统一 Semi.Avalonia 组件工具集（`UiKit.cs`）。
- `src/WardType.Pro`：**商业许可代码**。包含 Pro 专属功能、离线授权校验、签发工具和相关测试。详见 [Pro 商业许可](src/WardType.Pro/LICENSE-COMMERCIAL)。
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

## 贡献单语言包

语言包是 `WardTypeData/locales/` 里的独立 JSON 文件。

1. 在「偏好设置 → 自定义语言包」展开说明，点击「导出参考模板」，然后打开语言包目录。复制 `en-US.json` 并用目标语言的 BCP-47 代码命名，例如 `de-DE.json`。
2. 更新 `code` 和 `name`，只翻译 `translations` 里标识对应的值。保留英文标识和 `{0}`、`{1}` 等格式占位符。
3. 点击「刷新语言包」，选择新语言验证效果，再通过 Pull Request 提交 JSON。如果本地还有使用旧文案键的模板，请移出语言包目录再导出。

## Adding a Language Pack

Language packs are standalone JSON files in `WardTypeData/locales/`.

1. In **Settings → Custom Language Packs**, expand the guide and click **Export Templates**, then open the locales folder. Copy `en-US.json` and name the copy after the target BCP-47 language code, such as `de-DE.json`.
2. Update `code` and `name`, then translate the values in `translations`. Keep the English identifiers and format placeholders such as `{0}` and `{1}`.
3. Click **Reload Packs** and select the new language to check your work. Submit the JSON in a pull request. Move any old templates with text keys out of the locales folder before exporting new copies.

The same display text can have several identifiers. For example, these three entries can be translated independently.

```json
{
  "vault.password": "Password",
  "generator.random_password": "Password",
  "entry.login_password": "Password"
}
```
