# 设计决策

仅记录影响后续实现的已确认选择。每条写明日期、背景、备选、采用方案、代价、重新评估条件和相关代码或文档。新决策替代旧决策时保留关联。

## 2026-12-22 — 任意窗口排版采用「原位覆盖 + 拟真双语阅读层」双模式智能切换
- **背景**：参考图二为浏览器插件对网页 DOM 重排的英中交替效果，但外部桌面工具无法向任意 Win32/Electron/PDF 进程注入排版节点以增高原窗口。
- **备选**：(A) 仅原位单语覆盖；(B) 仅独立双语阅读窗；(C) 双模式 + 智能自动选择；(D) 桌面端 + 浏览器扩展双端并行。
- **采用方案**：选择 (C)，依据 `LayoutDocument.RecommendBilingualReader` 自动为长文开启图二式双语阅读层、为短界面开启原位覆盖，悬浮条与 `Ctrl+Shift+B` 随时一键互切。
- **代价**：需维护两套渲染视图与模式同步状态。
- **重新评估条件**：若后续明确以浏览器网页为主场景，可增补独立浏览器扩展。
- **相关代码**：`src/WindowsTranslation.App/Services/AppCoordinator.cs`、`src/WindowsTranslation.App/Windows/OverlayWindow.xaml.cs`。

## 2026-12-22 — OCR 采用 PP-OCRv5 中英双语模型（运行时按需下载）+ WinRT 兜底
- **背景**：`RapidOcrNet 1.0.2` 内置的 `latin_PP-OCRv5_rec_mobile_infer.onnx` 不含中文词表，遇到中文界面会产生严重拉丁乱码；而系统自带 WinRT OCR 对小字与压缩截图错字率偏高。
- **备选**：(A) 仅用 WinRT OCR；(B) 把 16MB 中文 ONNX 直接提交到 Git；(C) 运行时/设置页一键从 ModelScope 下载 `ch_PP-OCRv5_rec_mobile.onnx` + `ppocrv5_dict.txt` 到 `%AppData%`，无中文模型时用并行 WinRT 中文护栏兜底。
- **采用方案**：选择 (C)，兼顾仓库轻量、离线免费与中英双语高召回率。
- **代价**：新机器首次使用中文识别需在设置页点一次下载按钮（或走 WinRT 护栏兜底）。
- **重新评估条件**：若未来发布独立安装包（MSIX/Inno Setup），可在安装阶段打包中文模型。
- **相关代码**：`src/WindowsTranslation.Capture/Ocr/RapidOcrModelLocator.cs`、`src/WindowsTranslation.Capture/Ocr/RapidOcrOnnxEngine.cs`、`src/WindowsTranslation.Capture/Ocr/FallbackOcrEngine.cs`。

## 2026-12-22 — 豆包 TTS 同时支持 Seed TTS 3.0 新协议与旧版 2.0/1.0 协议
- **背景**：火山引擎 2026-12 发布的「语音合成 3.0（`Doubao-Seed-TTS-3.0`）」改用 `https://voice.cn-beijing.volces.com/api/v3/text-to-speech/{voice_id}/streaming` + `X-Api-Key` + JSONL `event` 流，不再使用 `openspeech.bytedance.com` 与 `X-Api-Resource-Id`。
- **备选**：(A) 仅保留旧版 2.0/1.0；(B) 仅支持 3.0 删除旧版；(C) 默认 3.0 协议并按模型/端点自动路由兼容旧版 2.0/1.0。
- **采用方案**：选择 (C)，默认面向 3.0 账号开箱即用，同时兼容存量 2.0/1.0 配置与音色。
- **代价**：Provider 内部需维护两套请求体与流式行解析分支。
- **重新评估条件**：若火山引擎下线旧版 `openspeech.bytedance.com/api/v3/tts/unidirectional`，可移除旧分支。
- **相关代码**：`src/WindowsTranslation.Providers/Tts/DoubaoTtsV3Provider.cs`、`src/WindowsTranslation.Core/Models/AppSettings.cs`、`src/WindowsTranslation.App/Windows/SettingsWindow.xaml.cs`。

## 2026-12-22 — 同语种跳过翻译与原位透出原像素
- **背景**：在中文界面（或中英混排窗口）开启翻译时，把已经是目标语言的文本重复送入 LLM 并贴白块会造成成本浪费与界面闪烁污染。
- **备选**：(A) 全部文本无条件翻译覆盖；(B) 在 `TranslationPipeline` 按目标语言过滤同语种与纯数字，在 `InPlaceOverlay` 跳过未变更块。
- **采用方案**：选择 (B)，显著提升中英混排界面可读性并减少无效 API 消耗。
- **代价**：依赖启发式字符比例判定，极端短混排词组可能需要手动调整阈值。
- **重新评估条件**：若引入多语种（法/德/西/俄等拉丁语系互译），需将同语种跳过逻辑升级为轻量语种检测。
- **相关代码**：`src/WindowsTranslation.Core/Services/TranslationPipeline.cs`、`src/WindowsTranslation.App/Windows/OverlayWindow.xaml.cs`。

## 2026-12-23 — OCR 与版面分析在一次请求内共享原图

- **背景与选择**　原流程先后解码同一份 PNG。性能分支将原始位图的所有权放在 Capture 的 [SkiaOcrFrame](../../src/WindowsTranslation.Capture/Ocr/SkiaOcrFrame.cs)，按需解码，等待识别和布局完成后释放。小图放大副本仅供识别，布局采样原始像素。
- **兼容性与代价**　Core 的 `ILayoutAnalyzer.RecognizeAndAnalyzeAsync` 提供原有两步实现。Skia 路径多维护一个请求对象和内部接口，避免 Core 引用 Skia 或由长期缓存的引擎持有截图。WinRT 仍接收 PNG，沿用此前的中英模型和降级策略。
- **重新评估条件**　第二阶段若要跨帧复用，先明确窗口、尺寸、DPI、设置变化和取消时的失效规则及内存上限。本次复用只在单次请求内有效。验证见 [检查点](../checkpoints/ocr-perf.md)。

## 2026-12-25 — 翻译管线采用同配置去重、首批前置与逐批刷新，TTS 采用限量 LRU 缓存与下一段预取
- **背景与选择**：长文翻译原先需等待全部批次完成后才展示结果，重复段与并发相同划词重复计费；连续朗读在每段排空后才串行请求云端导致显著段间静默。采用文档内按缓存键去重回填、并发划词单飞、多批流式首批前置（`400–700` 字）+ 默认并发 `4` + 逐批刷新覆盖层；TTS 侧引入 `16 MiB / 64` 条全参数区分 LRU PCM 缓存、排空期间预取下一段与 `240 ms` 流式抖动预缓冲。
- **兼容性与代价**：`onPartialDocument` 为可选参数，短文单批与无回调调用保持 1 次请求；已保存旧配置固定 `MaxConcurrency = 3` 时 5k 字符边界长文会多出 1 批；连播中途手动停止至多额外预取 1 段（仅入缓存不误播）；流式 240 ms 预缓冲在极小首包上增加轻微起播等待以换取不卡顿。
- **重新评估条件**：若后续改为 DeepSeek SSE 流式逐字输出或引入离线本地 TTS，可重新评估分批粒度与预缓冲时长。验证见 [translation-perf](../checkpoints/translation-perf.md)、[tts-perf](../checkpoints/tts-perf.md)。

## 2026-12-25 — 阅读器采用原地局部搜索与控件懒加载，并增设独立快捷键唤起的「输入翻译」窗
- **背景与选择**：`VirtualizingStackPanel` 会破坏跨段 `Run.BringIntoView()` 的搜索定位与变高卡片平滑像素滚动，因此保留 `StackPanel` 并改为悬停条/右键菜单懒加载、画刷冻结、`120 ms` 防抖原地过滤/局部高亮与 O(1) 朗读高亮。同时新增 `InputTranslationWindow`（默认 `Ctrl+Alt+I`），复用 `TranslationPipeline.TranslateSelectionAsync` 与 `NAudioTtsPlaybackController`，与覆盖层和划词窗通过 `AppCoordinator` 协调全局 `Esc` 让位和独立 `SpeechId` 朗读隔离。
- **兼容性与代价**：旧版 `settings.json` 缺少 `TranslateInput` 时自动回退默认 `Ctrl+Alt+I`；覆盖层显隐时注册/释放全局 `Esc` 会增加约 ~10 ms 开关耗时。
- **重新评估条件**：若未来单页文档常态超过 500+ 段，再评估分组虚拟化方案。验证见 [reader-perf](../checkpoints/reader-perf.md)、[input-translation](../checkpoints/input-translation.md)。
