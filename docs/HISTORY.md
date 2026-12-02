# 项目历史记录

- **[2026-12-01] [需求/决策] `已完成` 正式开启 Creem Live 购买**
  - 来源与影响：用户配置正式 API 密钥、商品及 Webhook 签名密钥。确认正式商品和回调事件后发布 `c41302a`。用待付款订单 WTO-73794315697848E486DC 验证官网连通正式收银台，未提交付款。

- **[2026-12-01] [需求/决策] `已完成` 建立项目状态与交接文档**
  - 来源与影响：按本地 `AGENTS.md` 初始化现状、模块看板与交接，完成 Windows 自动化测试基线验证。

- **[2026-11-29] [需求/决策] `已完成` 自动填充结束后显示短时结果提示**
  - 来源与影响：`ecc0ffc`（`v1.0.0`）增加填充与 TOTP 复制提示，保留目标窗口焦点。涉及 [提示窗](../src/WardType.App/Views/AutoTypeToastWindow.cs)。

- **[2026-11-29] [需求/决策] `已完成` 发行流程从 release 环境读取 Pro 公钥**
  - 来源与影响：`56d8dcc` 调整标签发行配置。涉及 [发行工作流](../.github/workflows/ci.yml)。

- **[2026-11-29] [需求/决策] `已完成` 暂停 Linux 应用测试**
  - 来源与影响：`39fc968` 将应用 CI 测试矩阵限定在 Windows、macOS，Linux 原生集成仍属 Phase 3。

- **[2026-11-29] [Bug] `已完成` macOS 快捷键与辅助功能授权刷新**
  - 原因与修复：`9b49110` 更新平台专用默认键位，并在回到应用后复核授权。涉及 [快捷键注册](../src/WardType.Core/Configuration/ShortcutRegistry.cs) 与 [平台服务](../src/WardType.App/Platform/PlatformServices.cs)。

- **[2026-11-28] [需求/决策] `已完成` 记住快捷面板默认填充模式**
  - 来源与影响：`12cb08b` 持久化偏好设置中的默认模式，面板内切换只影响本次打开。涉及 [偏好设置](../src/WardType.Core/Configuration/Preferences.cs)。

- **[2026-11-28] [Bug] `已完成` 修正不可用语言包处理与模板导出**
  - 原因与修复：`518bd07` 拒绝不可用语言包，并保留已导出的语言包模板。涉及 [本地化](../src/WardType.Core/Localization/I18n.cs)。
