# 架构导航

项目详细说明见 [README.md](../../README.md)。本项目采用四层分包架构（`WindowsTranslation.sln`）：

## 从请求到结果的关键路径
1. **触发与调度**：`src/WindowsTranslation.App/Services/AppCoordinator.cs` 协调 `FloatingBarWindow`、`GlobalHotkeyService`、`TrayIconService`、`RegionSelectionWindow` 与 `WindowAutoFollowService`。
2. **捕获 → OCR → 版面分析 → 翻译**：`src/WindowsTranslation.Core/Services/TranslationPipeline.cs` 串联：
   - `Win32WindowCaptureService`（`PrintWindow(PW_RENDERFULLCONTENT)` → 桌面 `BitBlt` 兜底，计算 64 位视觉哈希并检测 DRM 纯黑帧）；
   - `DefaultOcrEngineFactory` → `FallbackOcrEngine`（优先加载 `%AppData%\WindowsTranslation\models\v5-ch` 的 PP-OCRv5 中英双语模型，自适应 `ImgResize <= 2400` 与小图 `2×` 超分；若处于纯拉丁模型兜底状态则并行启用 WinRT 中文护栏）；
   - `SkiaLayoutAnalyzer`（深浅主题底色采样、多行分栏 X-Y Cut、基于 P35 行距的自适应段落聚类与中文首行缩进、非文本配图区域裁剪 `ImageRegion`、`RecommendBilingualReader` 判定）；
   - `TranslationPipeline.ShouldSkipTranslation` 跳过纯数字与已是目标语种的文本块，命中 `FileBackedTranslationCache` 直接复用，未命中项由 `DeepSeekTranslationProvider` 并发分批翻译。
3. **呈现与语音朗读**：
   - `OverlayWindow` 承载 `InPlaceOverlay`（跳过未变动块以保留原 UI 像素）与 `BilingualReader`（采样原页底色、原文在上译文在下、悬停微工具条）；
   - `NAudioTtsPlaybackController` 驱动 `DoubaoTtsV3Provider` 流式拉取 PCM 音频并实时高亮当前朗读段落。

## 数据所有权与外部依赖
- **本地配置**：`DpapiSettingsStore` 拥有 `%AppData%\WindowsTranslation\settings.json`（DPAPI 加密敏感字段）。
- **翻译缓存**：`FileBackedTranslationCache` 拥有本地 LRU 缓存，键为 `SHA256(targetLanguage, model, customPrompt, sourceText)`。
- **外部服务**：DeepSeek Chat Completions API、火山引擎 Doubao Seed TTS 3.0 HTTP Streaming API（及旧版 OpenSpeech V3 API）、ModelScope（可选一键下载 PP-OCRv5 中文模型）。

## 失败、重试与恢复边界
- 任意翻译请求通过 `CancellationTokenSource` 可被悬浮条 `⏹ 停止`、托盘菜单或快捷键立即中断，同时停止自动跟随与 TTS。
- DeepSeek 对 429/5xx 执行有限退避重试；单批失败不阻断其余批次，失败块保留原文并标记错误信息。
- OCR 主引擎失败或不可用时由 `FallbackOcrEngine` 降级至 Windows WinRT OCR 并透传提示。
- NAudio 音频设备异常会转为 `TtsPlaybackStatus.Error` 并提示用户，不导致主进程崩溃。
