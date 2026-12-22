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
