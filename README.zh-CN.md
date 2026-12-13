<div align="center">

# WardType

[English](README.md) · **简体中文**

**面向 Bitwarden 与 Vaultwarden 的现代桌面客户端与 Auto-Type 快捷填充工具**

[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia_UI-11.2-8B5CF6)](https://avaloniaui.net/)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20macOS%20%7C%20Linux%20(Planned)-0EA5E9)](#️-跨平台路线图)
[![源码许可：仅限个人使用](https://img.shields.io/badge/Source%20License-Personal%20Use-10B981.svg)](LICENSE)

[核心特性](#-核心特性) · [界面预览](#-界面预览) · [桌面规则协议 (`wardtype://`)](#-桌面规则与同步协议-wardtype) · [架构与安全](#-系统架构与安全设计) · [系统要求](#-系统要求与架构支持) · [快速开始](#-快速开始) · [源码构建](#-从源码构建与测试)

</div>

---

## 简介

**WardType** 定位为轻量、安全、无遥测的第三方 **Bitwarden** 桌面客户端与桌面端自动输入（Auto-Type）伴侣工具。它直接复用现有的 Bitwarden 官方云（US / EU）或自托管服务器（如 **Vaultwarden**）账号与加密保管库，在不修改服务端协议、不干扰官方浏览器扩展的前提下，补齐桌面原生应用的 **全局快捷搜索、窗口智能匹配、跨设备规则同步与键盘自动填充** 能力。

---

## ✨ 核心特性

**Free** 支持启用一个保管库、精确窗口规则、基础和单字段自动填充、手动同步及全部安全保护。**Pro** 增加多库并行、正则规则、自定义按键序列、填充后自动复制 TOTP 和后台自动同步。回到 Free 后，已保存的账号仍会全部显示，首个账号标为「使用中」。每个账号都可退出登录或移除。退出登录会保留账号及其顺序，移除首个账号后，下一个会自动启用。添加额外账号需要 Pro，已有的 Pro 规则可在重新激活后继续使用。

- **⚡ Spotlight 级全局快捷填充面板与集中式快捷键管理**
  - 按下全局热键捕获目标窗口和输入焦点。Windows 默认用 `Ctrl + Alt + Space`，macOS 默认用 `⌃⌘K`（Control + Command + K）。在 **「快捷键」** 页面点击现有组合键即可重新录制，冲突会显示在对应行，也可恢复默认快捷键。
  - 快捷填充面板根据目标应用和窗口标题推荐条目。选中条目后可使用以下按键：
    - `Enter`：执行当前选中的填充模式
    - `Ctrl + Enter` / `⌘↩`：执行「填充并登录」，序列末尾没有 `Enter` 时自动补上
    - `Ctrl + U` / `⌘U`、`Ctrl + P` / `⌘P`、`Ctrl + T` / `⌘T`：单字段填充用户名、密码或动态验证码（TOTP）
    - `Ctrl + Shift + C` / `⇧⌘C`：安全复制密码（默认 30 秒后自动核对并清空剪贴板，复制内容会排除在 Windows 剪贴板历史和云同步之外）。
    - `Ctrl + B` / `⌘B`：将捕获到的窗口关联为该条目的同步桌面规则
  - 在 **「偏好设置 → 自动填充 → 默认填充模式」** 中选择每次打开面板时使用的模式。设置保存到本机，重启后继续生效。在面板里切换模式只对本次打开有效。
  - **「智能填充（使用规则序列）」** 优先执行命中规则的专属序列，没有专属序列时使用全局默认序列。Pro 支持自定义这两种序列。**「基础填充」** 固定输入 `用户名 → Tab → 密码`，单字段模式只输入所选字段。所有模式使用同一套条目推荐规则。
  - **2FA 验证码接力**：可选开启自动填充含 2FA 的登录条目后，自动将当前 TOTP 动态验证码安全复制到剪贴板。
  - 自动填充完成后会短暂显示提示，验证码复制成功时也会一起说明。键盘焦点仍留在目标应用。
- **🎯 拖拽探测与校验已打开的窗口**
  - 在条目详情或规则编辑器中按住「拖到目标窗口」十字准星。光标下的桌面窗口会显示高亮边框，松手后自动捕获该窗口的属性，边框闪三下确认。拖动时按 **Esc** 可取消。
  - 点击匹配值下方的「校验窗口」，用当前的 **精确匹配** 或 **正则表达式**（Pro，限时 50 毫秒）查找已打开的窗口。界面会显示匹配数量，其中一个命中窗口的边框会闪三下。展开「高级选项」可查看生成的 URI 和可选的专属按键序列。
- **🔄 零侵入跨设备规则同步 (`wardtype://`)**
  - 桌面规则以 Bitwarden 原生 `login.uris` 中的 **「永不匹配」（`Never = 5`）** 方式随保管库端到端加密同步，多台电脑共享匹配规则，同时绝不污染浏览器扩展与移动端自动填充。
  - **双设备并发编辑**在更新已有条目或桌面规则前先同步，最近 60 秒内刚完成的同步会直接复用、不再重复全量下载；规则改动合并到刚拉取的条目（保留其他字段），若其他设备先写入则强制再同步后重试一次。完整编辑遇到版本冲突时仍会停止保存。
- **📋 自定义字段 (`{FIELD:字段名}`)、文件夹筛选与后台自动同步**
  - 主界面详情页直接展示、显隐切换、一键复制并编辑 Bitwarden 自定义字段；桌面规则序列支持 `{FIELD:字段名}` 占位符自动键入（适配企业 ERP/VPN 租户编码或二级口令）。
  - 支持按 **全部 / ★ 收藏 / 已绑规则** 以及 Bitwarden **文件夹** 筛选条目，支持解锁后每隔 15/30/60 分钟无感后台定时自动同步。
- **Windows 保管库极速模式**
  - Windows 默认开启。每个已解锁账号通过预连接的专用管道复用自己的进程，无需监听 TCP 端口。锁定、挂起或退出时结束进程。可在「核心管理 → 本机版本与性能」关闭，连接失败时按次调用 CLI。
  - Bitwarden CLI 自行管理本地保管库文件。降级后，旧版 CLI 可能需要全新的配置目录和重新登录。
- **🔐 跨平台内置快捷 PIN 与严格解锁保护**
  - 可在快捷填充面板中用主密码或内置快捷 PIN 解锁，保留目标窗口焦点。快捷 PIN 仅接受半角字母和数字，采用 `PBKDF2-SHA256`（210,000 次迭代）及 `AES-256-GCM`。连续输错三次会触发本地 PIN 清理。清理失败时 WardType 会提示并停用快捷 PIN。选择加密保存后，WardType 会在本机保存服务器和账号信息。通过 API Key 登录时也会保存 Client ID 和 Client Secret。主密码不会保存。
- **🛡️ 现代桌面框架兼容与输入安全防线**
  - 完美兼容 **Electron / Tauri / WPF / Qt / Avalonia** 等单窗口句柄（Single-HWND）渲染应用的 `Tab` 焦点跳转；支持可调单字符输入间隔防丢字。
  - 输入前等待修饰键释放并二次复核窗口焦点；**输入期间一旦检测到用户点击鼠标、按 `Esc` 或物理按键干预，立即中止填充**；自动识别管理员权限（UIPI 隔离）窗口，支持安全复制或按需一键提权重启。
- **🧰 内置实时 2FA 看板、密码/短语生成器、Semi.Avalonia 主题与核心管理器**
  - 全应用基于 **Semi.Avalonia** 统一视觉体系，支持顶部快捷切换 **跟随系统 / 浅色 / 深色** 主题，内置 30 秒实时倒计时的 RFC 6238 TOTP / Steam Guard 动态验证码看板、独立**密码与随机短语 (Passphrase) 生成器**、Windows 开机静默托盘自启、单实例二次点击唤醒与脱敏诊断报告导出。
  - 支持通过 HTTPS 镜像下载官方 `bw` 核心，失败时自动回退直连。每次下载均校验 ZIP 大小与 SHA-256，Windows 和 macOS 还须在运行下载的 CLI 前验证 Bitwarden 发布者签名。
- **⬆️ 内置软件自更新与多版本更新日志（关于与更新）**
  - 直连官方 GitHub Releases 查询，可选启动时静默检查，每 24 小时最多一次。配置加速前缀后可加速安装包下载。
  - 安装前强制核验文件大小和 SHA-256 摘要（支持 `SHA256SUMS.txt` 与 GitHub 官方 digest）。Windows 自动备份旧版、原子替换并重启，失败时回滚。macOS 在 Finder 中打开已校验的 `.dmg`/`.zip`。更新日志从 GitHub Releases 获取 Markdown 正文（优先使用已配置的 HTTPS 加速地址，加载失败时可重试），对中英双语日志会按当前界面语言自动展示中文（`zh*`）或英文分段，其余格式则完整回退展示。
- **🌐 可扩展单语言包国际化 (`WardTypeData/locales/*.json`)**
  - 默认跟随系统语言（`auto`），内置 **简体中文（`zh-CN`）**、**繁體中文（`zh-TW`）**、**English（`en-US`）** 和 **日本語（`ja-JP`）**。切换语言后，主窗口和托盘菜单立即刷新，已打开的弹窗在重新打开时使用新语言。
  - 默认 4 套语言纯内嵌于 `WardType.exe`，启动时不自动创建 `WardTypeData/locales/` 目录；有需要时可按需放入外部 `.json` 语言包（如 `de-DE.json`、`fr-FR.json`、`ko-KR.json`，也支持局部或完整覆写内置 4 种语言）到 `WardTypeData/locales/` 并点击「刷新语言包」即刻生效。
  - 如果构建时配置了站点，在「偏好设置 → 自定义语言包」点击「下载其他语言」即可在浏览器打开语言包目录。
  - 翻译时可从导出的 `en-US.json` 开始，保留 `vault.password` 等英文标识，只翻译对应的值。详见[贡献单语言包](CONTRIBUTING.md#贡献单语言包)。

---

## 📸 界面预览

### 主从式保管库与实时详情面板
![WardType 主窗口](docs/images/main-vault.png)

| Spotlight 全局快捷填充面板 | 拖拽窗口探测与规则校验 |
| :---: | :---: |
| ![快捷填充面板](docs/images/quick-access.png) | ![规则编辑器](docs/images/rule-editor.png) |

### 关于、SHA-256 自更新与多版本更新日志
![关于与更新](docs/images/about-updates.png)

---

## 📐 桌面规则与同步协议 (`wardtype://`)

WardType 支持在现有 Bitwarden 登录条目中添加一条或多条桌面规则 URI，原有网站 URI 完整保留。

### 1. URI 语法格式

```text
wardtype://<平台>/<匹配值>[?field=<字段>&match=regex&seq=<自定义按键序列>]
```

- **平台标识 (`<平台>`)**：`win`（Windows）、`mac`（macOS）、`linux`（Linux）。运行时仅评估当前操作系统对应的平台规则。
- **可读最小转义规范**：采用可读 IRI 最小转义编码，中文窗口标题、常见正则符号与 `{USERNAME}...` 序列直接以明文保存，在 Bitwarden / Vaultwarden 网页端也能一眼看懂并直接手改；仅对会破坏 URI 结构的极少数分隔符（`%`、`/`、`?`、`#`、`&`）及首尾/控制空白执行百分号转义，同时 100% 向后兼容全百分号编码 URI。
- **字段参数 (`field`)**：
  - Windows 支持：`exe`（应用可执行文件名，不区分大小写）和 `title`（窗口标题）。
  - macOS 支持：`bundle`（Bundle ID）、`app`（应用显示名称）和 `title`（窗口标题）。
  - Linux 支持：`exe`、`app` 和 `title`。
  - 省略 `field` 时为简写兼容模式：按当前平台可用属性依次尝试精确匹配。
- **匹配模式 (`match`)**：省略时默认精确匹配；正则规则**必须显式指定 `field` 并附加 `match=regex`**，运行时对无效表达式或超时（>50ms）规则自动安全跳过。
- **专属按键序列 (`seq`，可选)**：支持为特定桌面软件（如分步登录客户端）绑定专属填充序列，语法支持 `{USERNAME}`、`{PASSWORD}`、`{TOTP}`、`{FIELD:字段名}`、`{TAB}`、`{SHIFT+TAB}`、`{ENTER}`、`{DELAY 500}`。

| URI 示例 | 含义说明 |
| :--- | :--- |
| `https://example.com/login` | 标准网站 URI，保留供 Bitwarden 浏览器扩展按网址填充 |
| `wardtype://win/example-client.exe?field=exe` | Windows 精确比对目标应用的 EXE 文件名 |
| `wardtype://mac/com.example.client?field=bundle` | macOS 精确比对目标应用的 Bundle ID |
| `wardtype://win/财务系统登录?field=title` | Windows 精确比对窗口标题 `财务系统登录`（网页端直接可读） |
| `wardtype://win/^Finance.*?field=title&match=regex` | Windows 正则匹配以 `Finance` 开头的窗口标题 |
| `wardtype://win/steam.exe?field=exe&seq={USERNAME}{TAB}{PASSWORD}{ENTER}` | 匹配 `steam.exe` 并在填充密码后自动发送回车提交 |

### 2. 候选排序与浏览器隔离策略

1. **排序优先级**：快捷面板按以下顺序排列命中候选（同级候选并列展示，匹配仅调整推荐顺序，须经用户确认才执行填充）：
   `本机记忆`（本机特定 EXE 路径优先绑定） > `精确命中 · 应用身份（EXE / Bundle ID）` > `精确命中 · 应用显示名称` > `精确命中 · 窗口标题` > `正则命中` > `其余条目（按收藏与名称排序）`。
2. **来源徽章**：面板自动标注 `本机记忆`、`应用匹配` 或 `标题匹配`，正则命中的条目额外标注 `正则` 徽章。
3. **浏览器特殊处理**：常见浏览器进程名（如 `chrome.exe`、`msedge.exe`、`firefox.exe`、`Safari` 等）仅代表浏览器宿主而非具体业务站点。WardType 屏蔽针对浏览器进程身份的泛化应用匹配，网页账号继续由 Bitwarden 浏览器扩展按真实网站域名安全处理。

---

## 🏗️ 系统架构与安全设计

```mermaid
flowchart LR
    subgraph UI["共享界面层 (Avalonia 11 + Semi.Avalonia)"]
        Main["主窗口 (保管库 / 核心管理 / 快捷键 / 设置 / 关于与更新)"]
        Picker["Quick Access 快捷填充面板"]
        RuleEd["拖动探测与规则预览器"]
    end

    subgraph Core["跨平台核心层 (WardType.Core)"]
        Vault["IVault / BitwardenCliVault"]
        Engine["DesktopUriRule & CandidateRanker"]
        Crypto["TotpGenerator / QuickUnlockStore"]
        CoreMgr["CoreManager & AppUpdateManager (SHA-256 与签名核验)"]
    end

    subgraph OS["平台系统集成层"]
        Win["Windows (Win32 / SendInput / WTS / Authenticode)"]
        Mac["macOS (NSWorkspace / Accessibility / CGEvent / Carbon / codesign)"]
        Linux["Linux (X11 / Wayland - 规划中)"]
    end

    UI --> Core
    UI --> OS
    Vault -->|"Windows 专用管道 / 单次 CLI"| BW["Official Bitwarden CLI"]
```

### 安全边界说明（详见 [SECURITY.md](SECURITY.md)）
- **默认零主密码持久化**：主密码仅通过清洗后的环境变量传递给本地官方 Bitwarden CLI 换取内存解锁会话密钥，默认绝不写入磁盘。解锁会话始终仅保留在内存中，会在主动锁定、退出应用或按所选自动锁定策略（闲置超时、系统锁屏/睡眠，或运行期永不自动锁定——退出重开后仍需重新解锁）清除并取消正在执行的保管库操作。
- **填充焦点复核与中断保护**：快捷填充流程严格遵循 **「捕获 → 查找 → 确认 → 复核输入」** 四步闭环。切回原窗口后再次核验顶层窗口句柄、所属进程与线程及控件焦点；输入过程中实时监测物理鼠标按键与键盘修饰键/`Esc` 键，目标切换或人为干预时立即中止。
- **供应链多重校验**覆盖直连和镜像下载。WardType 核验 ZIP 大小与 SHA-256 摘要，在 Windows（Authenticode）和 macOS（`codesign`）验证 Bitwarden 发布者签名，然后运行 `--version` 核对版本并启用 CLI。
- **统一的 `WardTypeData/` 数据目录**。Windows 和便携构建的数据目录在可执行文件旁，macOS `.app` 的数据目录在 `~/Library/Application Support/WardType/WardTypeData`。目录包含 `settings.json`、启用快捷 PIN 后生成的 `quick-pin.bin`、下载的 CLI 版本目录 `core/`、更新暂存目录 `updates/` 和可选的语言包目录 `locales/`。每个账号的可选登录凭据和 CLI 数据分别存放在 `accounts/<id>/credentials.bin` 和 `accounts/<id>/vault/`。备份时复制整个目录。迁移到其他机器或系统用户时，可能需要重新登录并设置快捷 PIN。

---

## 💻 系统要求与架构支持

| 操作系统 | CPU 架构 | 最低系统版本 | 支持状态与说明 |
| :--- | :--- | :--- | :--- |
| **Windows** | **x64 (AMD64)** | **[.NET 10 支持的 Windows 版本](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md#windows)** | ✅ **完整原生支持**（提供轻量便携版 `portable.zip` 与免安装 .NET 独立版 `standalone.zip`） |
| **Windows** | **ARM64** | **Windows 11 ARM64** 及以上 | ✅ **原生客户端支持**（`win-arm64` 原生运行；底层官方 Bitwarden `bw.exe` 通过 Windows 11 Prism x64 模拟层无缝运行） |
| **Windows** | x86 (32-bit) / Win7 / Win8.1 | — | ❌ 这些平台没有 WardType 发行包 |
| **macOS** | **Apple Silicon (`arm64`)** | **macOS 15 Sequoia** 及以上 | ✅ **完整原生支持**（`.dmg` 内含独立免运行库的 `WardType.app`；原生 NSWorkspace、辅助功能、CGEvent、Carbon 热键与 `codesign` 校验） |
| **macOS** | **Intel (`x64`)** | **macOS 15 Sequoia** 及以上 | ✅ **完整原生支持**（`.dmg` 内含独立免运行库的 `WardType.app`，由 GitHub Actions `macos-latest` 构建，使用临时签名（ad-hoc）） |
| **Linux (X11)** | **x64 (`linux-x64`) & ARM64 (`linux-arm64`)** | 主流现代发行版 (glibc 2.35+ / Ubuntu 22.04+) | 🗓️ **Phase 3 规划中**（原生 X11 窗口捕获、拖动探测、XTest 自动填充、`XGrabKey` 全局热键、D-Bus 锁屏监听，搭配 Wayland `--quick-access` 优雅降级及 `AppImage`/`.tar.gz` 发行包） |

---

## 🚀 快速开始

1. **运行程序**：Windows 用户解压对应架构的发行包并运行 `WardType.exe`。轻量便携版需要 [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)，独立运行版已内置运行时。使用 `WardType.exe --tray` 可启动到系统托盘。macOS 用户打开对应架构的 DMG 或解压 ZIP，然后将 `WardType.app` 移到「应用程序」。
2. **准备核心**：WardType 要求官方 **Bitwarden CLI OSS 2025.9.0 或更新版本**。在「核心管理」点击「获取可下载版本」，列表会随分页加载更新，最多显示 20 个符合条件的稳定版本。选中版本后可「下载并启用」，也可通过「选择本地」选取已有的 OSS 可执行文件。启用前会检查版本和构建类型。可用 HTTPS 加速前缀加速下载，例如 `https://proxy.example.com/`，失败时自动回退直连 GitHub。
3. **连接与解锁**：点击左侧「**连接账号**」打开原生登录表单（支持切换官方云 US / EU 或自建 Vaultwarden，支持 **API Key + 主密码** 及 **邮箱 + 主密码 + 2FA** 登录，全程后台静默执行不弹黑框）。可以加密保存服务器和账号信息到本机，使用 API Key 登录时也会保存 Client Secret。解锁仍需输入主密码或快捷 PIN。
4. **绑定与自动填充**：
   - 在主窗口选中条目，把「按住拖到目标窗口」拖到桌面软件上，在编辑器里确认后同步规则。
   - 将光标放入登录输入框，Windows 上按 **`Ctrl + Alt + Space`**，macOS 上按 **`⌃⌘K`** 打开快捷填充面板。确认条目和模式后，按 **`Enter`** 执行填充。

---

## 🛠️ 从源码构建与测试

### 环境要求
- [.NET 10 支持的 Windows 版本](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md#windows)（`win-x64` 与 `win-arm64`）或 macOS 15 Sequoia+（`osx-arm64` 与 `osx-x64`）
- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

### 一键测试与打包

**Windows（PowerShell）：**

```powershell
# 构建并打包 Windows x64（AMD64）便携版
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1

# 构建不含 WardType Pro 的 Free 版
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Free -OutputDirectory bin\free

# 构建并打包 Windows ARM64 原生版
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Runtime win-arm64 -OutputDirectory bin\arm64

# 如需免装 .NET 运行时的独立单文件版，附加 -SelfContained
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Runtime win-x64 -SelfContained
```

**macOS（终端 — 自动生成含 Retina `.icns` 图标的 `WardType.app`、`.zip` 与 `.dmg`）：**

```bash
# 自动识别本机芯片（Apple Silicon osx-arm64 或 Intel osx-x64），执行测试并打包 .app / .dmg / .zip
./packaging/macos/build-macos.sh

# 显式构建 Apple Silicon 或 Intel 发行包
./packaging/macos/build-macos.sh --runtime osx-arm64 --output dist/macos
./packaging/macos/build-macos.sh --runtime osx-x64 --output dist/macos

# 构建不含 WardType Pro 的 Free 版
EnableWardTypePro=false ./packaging/macos/build-macos.sh
```

GitHub Releases 提供两个 macOS DMG，Apple Silicon 对应 `WardType-<tag>-macos-arm64.dmg`，Intel 对应 `WardType-<tag>-macos-x64.dmg`。GitHub Actions 手动预览构建也以 DMG 打包 macOS 版本。本地构建时可传入 `--no-zip` 跳过 ZIP 打包。

Windows 脚本会运行包含无头 UI 测试在内的全套测试，再生成 `WardType.exe` 和 ZIP。macOS 脚本会运行跨平台测试，再打包 `WardType.app`。

如果仅需运行测试套件：

```bash
dotnet test WardType.sln --configuration Release
```

移除 `src/WardType.Pro/` 后仍可构建 Free 版。包含 Pro 的构建默认以 Free 模式启动，在「关于与更新」输入有效激活码即可启用 Pro。发行构建通过同名 MSBuild 属性或环境变量 `WardTypeProPublicKey`（Base64 编码的 DER ECDSA P-256 SPKI 公钥）和 `WardTypeReleaseDateUtc`（固定 UTC 发布日期，格式为 `yyyy-MM-dd`）启用验签。签名私钥由发卡端保管。激活码格式为 `WT1.<base64url JSON 载荷>.<base64url 签名>`，对原始 UTF-8 载荷执行 ECDSA P-256/SHA-256 签名，签名采用 IEEE P1363 格式。客户端比较本版本发布日期与签名载荷中的 `updatesUntil`，购买所覆盖的版本可长期使用。

构建时配置了 HTTPS 申请页后，「关于与更新 → WardType Pro」会显示「获取激活码」。授权方需要机器码时，可点击「复制机器码」。机器码在本地生成，打开申请页时不会发送机器码。授权载荷签入 `machineCode` 即绑定该设备，已有的不含该字段的授权仍可迁移使用。激活后，展开「更换激活码」可再次使用录入区，「退出本机激活」位于 Pro 卡片标题栏。

授权方可使用保存在仓库之外的 P-256 私钥 PEM 离线签发：

```shell
dotnet run --project src/WardType.Pro/Issuer -- public-key /path/to/private.pem
dotnet run --project src/WardType.Pro/Issuer -- issue /path/to/private.pem <WTM1-machine-code> <yyyy-MM-dd> WardType-Pro.lic
```

第一条命令的输出用于设置 `WardTypeProPublicKey`，第二条命令生成的 `.lic` 交给申请人。

在 **Settings → Environments → release** 按下表配置 **Environment variables** 和 **Environment secrets**。推送 `v*` 标签会构建并发布发行包，向 `main` 提交 Pull Request 会运行 Windows 和 macOS 的测试，直接推送 `main` 不触发该工作流。如果仓库或组织级已经设置了同名变量，请迁移到该环境，避免旧值覆盖发布配置或填入留空的选项。如果该环境限制发布引用，请放行 `v*` 标签。

| 环境变量 / Secret | 填写内容 |
| --- | --- |
| `WARDTYPE_UPDATE_REPOSITORY` | WardType 的 GitHub 仓库，例如 `your-org/wardtype-releases`。标签发行必填。 |
| `WARDTYPE_PRO_PUBLIC_KEY` *（Environment secret）* | 发卡端生成的 Base64 P-256 公钥。标签发行必填。 |
| `WARDTYPE_PRO_REQUEST_URL` | 获取激活码的 HTTPS 页面，可选。应用也会用同一站点的 `/locales` 页面提供语言包下载。留空时隐藏两个链接。 |
| `GEMINI_CHANGELOG_MODELS` | 可选，逗号分隔的 Gemini 更新日志模型降级顺序，默认 `gemini-4-hydrogen,gemini-3.8-flash`。 |
| `GEMINI_API_KEY` *（Environment secret）* | 可选 Google AI Studio API Key，用于生成中英双语更新日志。标签发行依次尝试 `GEMINI_CHANGELOG_MODELS`，Gemini 不可用时回退到 Conventional Commits 分类日志。 |

`WARDTYPE_UPDATE_REPOSITORY` 接受 `owner/repo` 或完整的 HTTPS GitHub 仓库地址。流水线会验证公钥，从标签提取固定的 UTC 发布日期，并发布为 `wardtype-release-date.txt`，供更新器判断 Pro 更新资格。如需在不重新打包的情况下刷新已发布版本的更新日志，可手动运行 **Regenerate Release Notes** 工作流。本地打包可使用同名 MSBuild 属性或环境变量 `WardTypeUpdateRepository` 和 `WardTypeProRequestUrl`。缺少更新仓库配置的构建会在「关于与更新」显示配置提示。Bitwarden CLI OSS 固定从官方 `bitwarden/clients` 仓库下载。

### 目录结构

```text
├── .github/workflows/            # GitHub Actions 跨平台测试与发布、手动预览打包与重生成更新日志工作流
├── .github/scripts/              # 中英双语 Gemini + Conventional Commits 更新日志生成脚本与单元测试
├── docs/images/                  # README 界面实测渲染截图
├── packaging/macos/              # macOS .app 应用包构建脚本（build-macos.sh、Info.plist.template、1024px 品牌图标）
├── src/
│   ├── WardType.Core/           # 跨平台核心库（保管库通信、URI 规则、排序、TOTP、加密存储、i18n、核心管理）
│   ├── WardType.App/            # Free 桌面应用、Avalonia 控件与系统集成
│   └── WardType.Pro/            # 商业版功能集成与离线验签
├── tests/
│   └── WardType.Tests/          # xUnit 单元测试、双设备并发模拟测试与 Headless UI 渲染核验
├── Directory.Build.props         # 统一编译属性与版本元数据
├── SECURITY.md                   # 安全架构说明与漏洞私密披露策略
├── CONTRIBUTING.md               # 参与贡献与单语言包翻译 PR 指南
├── WardType.sln                 # Visual Studio / .NET 解决方案
└── build.ps1                     # Windows 自动化测试与单文件发布脚本
```

---

## 🗺️ 跨平台路线图

| 阶段 | 平台范围 | 状态与验收重点 |
| :--- | :--- | :--- |
| **Phase 1** | **Windows** | **已实现** — 完整支持现代 Avalonia 主从界面（深浅主题）、Spotlight 快捷填充、按住拖动窗口探测（含 UWP 穿透）、`wardtype://` 精确与正则规则同步、双设备并发合并与冲突保护、自定义字段（`{FIELD:字段名}`）、文件夹筛选与自动同步、独立密码/短语生成器、自定义热键录制、内置快捷 PIN 解锁与单语言包 i18n（x64 与 ARM64）。 |
| **Phase 2** | **macOS** | **已实现** — 原生集成 `NSWorkspace` / `NSRunningApplication`（Bundle ID、应用名、原生应用图标 PNG 与窗口焦点恢复）、Accessibility API（`AXUIElement` 焦点窗口标题读取与一键授权引导）、`CGWindowListCopyWindowInfo` 按住拖动探测、`CGEvent` Unicode 自动填充与物理键鼠干预实时中止、Carbon `RegisterEventHotKey` 全局热键、`CGSession` 锁屏/休眠自动锁定、`codesign` 核心签名校验，以及 Apple Silicon (`macos-arm64`) 和 Intel (`macos-x64`) 的 DMG 自动发布流水线。 |
| **Phase 3** | **Linux — X11 (`x64` & `arm64`)** | **规划中** — 完整原生 X11 平台层（`libX11` / `libXtst` 窗口捕获、拖动探测、支持 Unicode 的 XTest 安全注入与物理键鼠中止保护、`XGrabKey` 全局热键、D-Bus 锁屏/休眠监听），兼容 Wayland 优雅降级（`--quick-access` 触发与安全复制），并提供 `linux-x64` 与 `linux-arm64` 的 `AppImage` / `.tar.gz` 自动构建。 |

---

## 📚 设计参考与致谢

- [Bitwarden URI Match Detection](https://bitwarden.com/help/uri-match-detection/) & [Bitwarden Official CLI](https://bitwarden.com/help/cli/)
- [Keyguard](https://github.com/AChep/keyguard-app) — 桌面端快捷搜索交互、目标窗口捕获与填充期间键鼠干预中止机制参考

## 📄 许可

WardType 源码可供审查。[WardType 个人使用许可](LICENSE)允许为个人非商业用途构建、修改和运行 Free 版。源码或二进制的商用、再分发，包括改名后发布，均须另行取得许可。

`src/WardType.Pro/` 目录和官方构建中的 Pro 组件采用 [WardType Pro 商业许可](src/WardType.Pro/LICENSE-COMMERCIAL)。购买 Pro 后，可按购买条款使用授权覆盖的官方版本。

在「关于与更新 → 第三方许可」可打开各依赖的官方许可页面；完整许可条文已内嵌在应用中，可在此直接查阅。

Bitwarden® 是 Bitwarden Inc. 的注册商标。WardType 是独立项目，与 Bitwarden Inc. 无隶属关系。
