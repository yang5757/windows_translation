# 工作交接

每次按任务标识记录。保留其他进行中的任务。接手时用实际代码与测试核实这些信息。

## 任务、日期、分支与基准版本
- **任务标识**：`windows-translation-mvp`
- **交接日期**：2026-12-22
- **分支**：`main`
- **远端仓库**：`https://github.com/yang5757/windows_translation.git`
- **代码基准提交（交接文档提交前）**：`4a83d00`（前置里程碑：`a55ea1c` → `dac4269` → `c47b21c` → `d466586` → `c6225a3` → `b853097` → `4a83d00`）

## 已修改文件和关键决策
- **核心与翻译管线**（`src/WindowsTranslation.Core/`）：领域契约、`AppSettings`（默认指向豆包 Seed TTS 3.0）、`TranslationPipeline`（含同语种/纯数字跳过与并发批量翻译）。
- **捕获、OCR 与版面分析**（`src/WindowsTranslation.Capture/`）：
  - `Win32WindowCaptureService` / `Win32CaptureInterop` / `ImageMetricsHelper`；
  - `RapidOcrModelLocator`（优先自动加载 `%AppData%\WindowsTranslation\models\v5-ch` 的 PP-OCRv5 中英双语模型，支持一键下载）、`RapidOcrOnnxEngine`（`DoAngle=false`、自适应 `ImgResize <= 2400` 与小区域 `2×` 超分）、`WinRtOcrEngine`、`FallbackOcrEngine`（纯拉丁兜底时并行 WinRT 中文护栏）；
  - `SkiaLayoutAnalyzer`（深浅主题采样、多行分栏防误判、基于 P35 行距的自适应段落合并与中文首行缩进、非文本配图裁剪 `ImageRegion`）。
- **外部服务与存储**（`src/WindowsTranslation.Providers/`）：`DeepSeekTranslationProvider`、`DoubaoTtsV3Provider`（原生 Seed TTS 3.0 + 兼容旧版 2.0/1.0）、`NAudioTtsPlaybackController`、`DpapiSettingsStore`、`FileBackedTranslationCache`。
- **WPF 桌面界面**（`src/WindowsTranslation.App/`）：`AppCoordinator`（智能双模式自动选择 + `StopAndPauseTranslation`）、`FloatingBarWindow`（含 `⏹ 停止` 与 `→ 中文 / → 英文 / → 日文` 快切）、`OverlayWindow`（图二式无缝双语阅读流 + 跳过同语种的原位覆盖）、`RegionSelectionWindow`（已修透明命中背景）、`SettingsWindow`（含豆包 3.0 音色联动与中英 OCR 模型一键下载）、`TrayIconService`、`GlobalHotkeyService`、`WindowAutoFollowService`。
- **文档与测试**：根目录 `README.md`；`tests/WindowsTranslation.Tests/` 共 29 个自动化测试；关键架构取舍与复盘经验已沉淀至 `.agents/memory/decisions.md` 与 `.agents/memory/lessons.md`。

## 已运行的检查、结果及尚未验证的范围
- **已验证通过**：
  - `dotnet test WindowsTranslation.sln -c Debug --nologo`：29 通过 / 0 失败 / 0 跳过。
  - `dotnet build WindowsTranslation.sln -c Release --nologo`：0 警告 / 0 错误。
  - 实机本地渲染核验：使用真实 PP-OCRv5 模型与 WPF 窗口对深色长文样例完成了 `BilingualReader`、`InPlaceOverlay`、`FloatingBarWindow`、`SettingsWindow` 截图核验。
  - Git 敏感文件检查：确认 `settings.json`、`.env`、`*.onnx`、`bin/`、`obj/` 均未被追踪。
- **尚未验证的范围**：
  - 需用户真实 API Key 的在线云端端到端调用（DeepSeek 真实译文质量与豆包 Seed TTS 3.0 真实音频流回放）尚未在无 Key 环境下执行，需用户在软件「设置」中填入凭据后点击「测试连接」验证。
  - 跨多显示器异构 DPI（例如主屏 150% + 副屏 100%）实时拖动框选与窗口跟随尚未在双屏物理设备上实测。

## 下一步可直接执行的操作和风险
1. **立即实测在线闭环**：启动 Release 可执行文件，在「设置」中分别验证 DeepSeek 与豆包 TTS 3.0（下拉重新选中任意 `3.0` 音色自动切到 `voice.cn-beijing.volces.com`）的「测试连接」，再分别测试英译中长文、中译英窗口、框选翻译与 `⏹ 停止` 按钮。
2. **后续迭代建议（按优先级）**：
   - 增加单文件发布配置（`dotnet publish -r win-x64 --self-contained`）或安装包脚本，便于免装 .NET 9 运行时分发；
   - 若高频出现长网页跨屏阅读，可评估新增「滚动长截屏拼接」或轻量浏览器扩展；
   - 若扩展到非中文的拉丁语系互译（如法→英、德→英），升级 `TranslationPipeline.ShouldSkipTranslation` 为轻量语种识别。
3. **注意事项**：
   - 重新构建 `Release` 前请先从托盘退出正在运行的 `WindowsTranslation.App.exe`，避免文件占用锁。
   - 切勿提交本机 `%AppData%\WindowsTranslation\settings.json` 或 `.onnx` 模型文件。
