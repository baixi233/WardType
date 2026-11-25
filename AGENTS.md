# WardType Project Rules

## 1. Git 提交与任务衔接规范
- 修改完成后优先完成测试与重新打包（`bin\WardType.exe`），等待用户实测反馈；不要擅自 `git push`。
- **新任务开始前自动提交上一轮改动**：如果当前工作区存在上一轮已验证但尚未提交的修改，且用户未对该改动提出进一步调整意见、直接发起**新任务**时，**必须先将上一轮改动干净提交（`git commit`）到本地仓库，再开始执行新任务**，避免不同任务的变更混入同一个提交。
- 仅暂存受版本控制的源码、测试、文档与脚本变更，禁止将本地运行期数据（`WardTypeData/`）或构建产物（`bin/`）提交到仓库。

## 2. UI 与 Semi.Avalonia 规范
- 全应用界面统一由 `Semi.Avalonia` 托管，[App.axaml](src/WardType.App/App.axaml) 仅保留 `<semi:SemiTheme />`，不要引入与官方主题冲突的自定义控件模板覆写。
- 编写或优化界面前参考官方 `https://irihitech.github.io/Semi.Avalonia/llms.txt`，只使用官方列出的样式类、ControlTheme 变体（如 `SolidButton`、`OutlineButton`、`BorderlessButton`、`CardBorder`、`TagLabel`、`ButtonRadioButton`、`RadioButtonGroupBorder`、`clearButton`、`revealPasswordButton`、`TextArea` 等）与 `SemiColor*` 资源键。
- 所有页面与弹窗必须同时兼容 **亮色 / 暗色 / 跟随系统** 三种主题模式。

## 3. 文档、数据目录与安全规范
- **双语 README 同步**：更新文档时必须同步维护 [README.md](README.md)（英文默认）与 [README.zh-CN.md](README.zh-CN.md)（1:1 中文镜像）。
- **便携数据目录**：运行期数据统一位于 `WardTypeData/`；内置 4 套默认语言，不在启动时自动创建 `WardTypeData/locales/` 目录。
- **隐私保护**：严禁读取、打印或记录用户本地的 `WardTypeData/vault/`、`credentials.bin`、`quick-pin.bin` 等真实凭据与保管库数据。

## 4. 构建与验证
- 源码或界面修改后，使用 `powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Runtime win-x64 -OutputDirectory bin` 运行全套单元测试（含无头 UI 渲染测试）并生成最新可执行文件。
- 打包前若检测到 `bin\WardType.exe` 仍在运行，直接先终止该 `WardType.exe` 进程及其附带的 `bin\WardTypeData\` 下 `bw.exe` 进程，随后直接覆盖打包，无需等待用户手动退出。
