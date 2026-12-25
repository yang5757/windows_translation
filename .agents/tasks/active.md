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

## 性能优化计划 · 已完成 6/6（全部完成）

分支 `codex/performance-optimization`，总基线 `21385e4`。每阶段保留改动前的对照数据，单独记录新增收益。接手前先看 [交接](handoff.md) 中的未提交文件和测量范围。

### 第一阶段 · OCR 计算、内存和解码（ocr-perf，已完成）

- [x] 固定版本和模型，建立 .NET 9 可复现基准。见 [检查点](../checkpoints/ocr-perf.md)。
- [x] 对照 OCR 数组分配及截图解码开销，保留原有识别和取消语义。
- [x] 验证输出、完成双配置测试及交接。

### 第二阶段 · 自动跟随和截图（follow-perf，已完成）

- [x] 测量静止、滚动、局部变化、最小化恢复、临时变化和重译触发延迟。详见 [第二阶段检查点](../checkpoints/follow-perf.md)。
- [x] 背景探测跳过 PNG 编码，完整截图降低无损编码开销。验证图像往返、黑屏判断、失效窗口、切窗和取消。
- [x] 静止降频，变化后复查。仅在同窗口、尺寸、DPI、OCR 配置和完整 PNG 匹配时复用分析结果。
- [x] 框选期间暂停自动探测，拖动按帧合并更新，松手按实际终点取图，验证反向拖动、极小选区和取消。

### 第三阶段 · 翻译请求和首批译文（translation-perf，已完成）

- [x] 从 `TranslationPipeline` 和 `DeepSeekTranslationProvider` 分别测缓存命中、重复段落、长文及划词的请求数、首批可见时间和全部完成时间。详见 [第三阶段检查点](../checkpoints/translation-perf.md)。
- [x] 合并同一翻译配置下的重复请求，按原段落 ID 回填。比较分批大小和并发上限，逐批显示译文。验证顺序、强制翻译、局部失败重试和取消后旧结果隔离。

### 第四阶段 · 朗读首音和段间停顿（tts-perf，已完成）

- [x] 在 `NAudioTtsPlaybackController` 分开计时请求、首个音频块、实际开始播放和段间空隙。覆盖划词手动、自动朗读及文档连续播放。详见 [第四阶段检查点](../checkpoints/tts-perf.md)。
- [x] 评估下一段预取和限量音频缓存，按文本、音色及合成参数区分。记录命中率、额外请求数和内存，验证停止、跳段、切声源及关闭弹窗后不会误播。

### 第五阶段 · WPF 阅读器和搜索（reader-perf，已完成）

- [x] 以 `OverlayWindow.OnReaderSearchChanged` 为入口，记录长文开窗、连续搜索、滚动及朗读高亮时的界面响应和分配量。详见 [第五阶段检查点](../checkpoints/reader-perf.md)。
- [x] 减少每次输入引起的全文重建，评估搜索防抖、局部高亮和可见段落渲染。核对命中数、上下项导航、滚动位置和朗读定位。

### 第六阶段 · 整机稳定性和回归（stability-regression，已完成）

- [x] 对照总基线运行空闲、自动跟随、连续翻译朗读、反复打开关闭及取消恢复。记录进程 CPU、私有内存与工作集、句柄、Gen2 次数、耗时中位数及第 95 百分位。详见 [第六阶段检查点](../checkpoints/stability-regression.md)。
- [x] 检查缓存上限、任务退出和资源释放。复测四组 OCR、暗色断行和短句切换，区分模拟与真实服务结果，汇总各阶段收益、回退项及 Debug、Release 测试。

## input-translation · 快捷输入翻译（已完成）

- [x] 新增全局快捷键 `Ctrl+Alt+I`（可自定义/清空/预设/冲突校验，兼容旧配置）以及悬浮条与托盘入口。
- [x] 新增 `InputTranslationWindow`，支持打开即聚焦、`Enter` 翻译、`Shift+Enter` 换行、即时切语种、美式音标、复制译文、独立朗读译文/原文及 `Esc`（含全局热键让位）关闭并停止对应翻译与朗读。
- [x] Debug 与 Release 均 72/72 通过，完成 .NET 9 WPF Release 实测（`INPUT_TRANSLATION_VERIFY_OK`）。详见 [检查点](../checkpoints/input-translation.md)。
