# 进行中的任务

适用于跨会话任务。按任务或分支分段，保留其他人的条目。完成后移除对应的临时进度。

## 目标与验收条件
- **任务**：`windows-translation-mvp`（分支 `main`）— Windows 任意窗口翻译软件（双模式排版 + DeepSeek API + 豆包 TTS 3.0 + 中英双语 OCR + 中译英切换 + README 与 Git 远端推送）。
- **核心验收条件**：
  - [x] Win32 窗口/区域捕获、PP-OCRv5 中英双语 OCR + WinRT 兜底、Skia 版面与配图分析；
  - [x] 原位覆盖层 + 图二式拟真双语阅读层（含智能切换、同语种跳过与停止/暂停控制）；
  - [x] DeepSeek API 批量翻译 + 悬浮条中英日快切；
  - [x] 豆包语音合成 3.0（`Doubao-Seed-TTS-3.0`）与旧版 2.0/1.0 双协议流式朗读 + NAudio 播控；
  - [x] 全部单元测试（29/29）与 Debug/Release 构建 0 警告 0 错误通过；
  - [x] `README.md`、`dev-reflect`、`dev-handoff` 沉淀并推送至远端仓库。

## 已完成及验证证据
- `a55ea1c` → `4a83d00`：完成 Core / Providers / Capture / App 全部模块实现、图一实机 Before/After 视觉验收、豆包 3.0 协议升级、框选/停止/中英 OCR/自适应分段/中译英修复与优化。
- 自动化验证：`dotnet test WindowsTranslation.sln -c Debug` 29/29 通过；`dotnet build WindowsTranslation.sln -c Release` 0 警告 0 错误。

## 待完成和阻塞
- 无代码阻塞；后续可选增强项见 `.agents/tasks/handoff.md`（真实在线 API Key 端到端冒烟、打包发布单文件/安装程序、滚动长截屏等）。

## ux-fixes · 体验修复

- [x] 修复已复现的 6 项 P0 与 10 项 P1。范围为翻译反馈、OCR 与语言判断、取消、跟随、覆盖层和配置交互。
- [x] Debug 和 Release 各 41 项测试通过，另以隔离配置执行 WPF 连续操作。详见 [检查点](../checkpoints/ux-fixes.md) 和 [交接记录](handoff.md)。

## p2-ui · 桌面界面优化

- [x] 悬浮条布局和偏好、首次设置、快捷键预设、窗口搜索与收藏、原位交互和双语阅读器。
- [x] Debug 和 Release 各 44 项测试通过，完成隔离环境 WPF 操作和前轮回归。未验证项见 [检查点](../checkpoints/p2-ui.md) 和 [交接记录](handoff.md)。

## selection · 快捷键划词翻译

- [x] 核对 P2 交付、复盘、建立开发分支。
- [x] 配置可录入、清空、检查冲突，支持读取旧文件。选区取词与翻译不依赖截图。
- [x] 验证外部窗口、空选区、取消和设置保存，文档与证据见 [检查点](../checkpoints/selection.md)。
- [x] 增加划词朗读、手动与自动模式、本地美式音标及显示开关。验证设置回读、声源切换、跨进程取词和关闭行为。
