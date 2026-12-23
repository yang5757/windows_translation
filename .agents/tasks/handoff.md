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

## ux-fixes · 用户体验修复

基于 `main` 的 `e2a65c8`，与下方 P2 改动一并按模块提交。Core 区分空结果、跳过、部分和全部失败，允许显式强制重译。Capture 在放大后碎片化时复试原尺寸。App 修复任务取消、覆盖层定位、跟随暂停与恢复、语言同步、设置错误反馈和阅读器主题与搜索。

- Debug、Release 均已构建，0 警告、0 错误，两个配置各 41/41 测试通过。命令见 [检查点](../checkpoints/ux-fixes.md)。
- Release WPF 实测使用独立配置与测试窗口，验证缺密钥、缓存、强制重译入口、设置保存失败与成功回读、跨页快捷键冲突、浅色按钮、搜索重置、区域捕获后切换模式和 Esc 取消选区。260×77 选区往返后恢复原尺寸，移动阅读器后原位坐标恢复。捕获或 OCR 中停止五次，按钮均可用。隐藏后更换内容未弹出，停止后重新跟随能读取新内容。
- 同一份九行文章在深色和浅色背景下各测 740、879、880、881、900px 宽，十组都匹配九行。语言跳过依旧是启发式判断。无法确定时会送翻译服务，可能增加调用。强制重译使用上次截图并绕过缓存。
- 未验证实际云端译文与音频、物理多屏混合缩放。下一步可在获得授权后验证这些场景。本次未实施 P2 界面改版和 P3 新功能清单。

## p2-ui · P2 界面优化

本地提交 `0e17f10` 包含核心逻辑、OCR 与回归测试，`b5124e2` 包含桌面交互和界面改动。见 [检查点](../checkpoints/p2-ui.md) 和 [操作说明](../../README.md)。

- 悬浮条默认折叠第二行，支持位置、吸附、不透明度、空闲收起和朗读、显隐两个常用按钮的固定。首次配置可直接框选。快捷键预设保存后生效。
- 选窗按标题和进程名搜索，使用 DWM 预览。收藏按进程名保存，最近 10 个窗口和最多 30 个画面的阅读位置仅在本次运行内保留。
- 原位支持长译文悬停、空格查看原文及右键段落操作。阅读器支持三种布局、排版、搜索定位、自动滚动和导出。新增测试覆盖旧配置兼容和偏好读写、单段重译、全文导出。
- Release 界面实测使用独立配置和受控窗口。21 条模拟候选中能选到第 21 条并看到测试窗口预览。悬浮条空闲收起到约 85 DIP，能恢复。14 段样文可定位第 9 个匹配并恢复阅读位置。260×77 选区切换到阅读器后可恢复，Esc 取消选区保留原结果。捕获和识别期间共停止 5 次，按钮均可用。隐藏和重启跟随通过。
- 未连接实际云端，未测混合 DPI 多屏和系统另存为对话框。后续回归可优先补测这些场景。未实施 P3。

### P2 交付与划词翻译交接

已核实 main 的本地提交为核心与测试 `0e17f10`、桌面 `b5124e2` 和文档 `ce1601f`。交接时工作区干净，未推送。Release 提交前重新构建通过，44 项测试全部通过。之后的划词翻译开发基于 `ce1601f`，见 [任务](active.md)。

## selection · 划词翻译

开发分支 `codex/selection-translation`，基线 `ce1601f`。核心逻辑、离线词典与测试见 `d741333`，桌面应用与设置见 `099b74b`。本文包含 P2 交接补记和复盘。

- `GlobalHotkeyService` 注册 Ctrl+Alt+G，设置 → 覆盖与快捷键支持改键、清空、预设和冲突校验。打开设置暂停本程序的全局快捷键，关闭后按已保存配置重新注册。
- `SelectedTextReader` 通过 UI Automation 从前台焦点元素及所属文档获取连续选区，拒绝密码框和空选区。取词不使用剪贴板，不自动截屏。无法取词时用户可主动选择框选。
- `AppCoordinator` 将每次请求与 `SelectionWindow` 生命周期绑定，`TranslationPipeline.TranslateSelectionAsync` 使用当前目标语言、缓存和翻译服务。弹窗关闭或再次触发取消旧请求，不替换阅读器文档。
- Debug、Release 各 47/47 通过。独立 WPF 和 WinForms 文本框实测，模拟延迟响应时连续触发两次取消一次，第三次命中缓存。选区外文字未进入模拟请求，取词前后剪贴板序号不变。快捷键测试曾遇到应用启动重复注册，已换成基础 Application 单协调器重新验证，见 [复盘](../memory/lessons.md)。
- 命令及未覆盖范围见 [检查点](../checkpoints/selection.md)。下一步可测浏览器、Office 及混合 DPI 的弹窗位置，对不暴露选区的应用保留手动框选。

### 划词朗读和音标补充

- 设置中心新增「划词翻译」。`OverlaySettings` 保存朗读模式、内容和音标开关。默认手动朗读译文，音标默认显示。每个弹窗有独立语音段落标识，关闭时仅停止对应朗读。
- 英语音标使用本地 `Resources/en_US.txt.gz`，同目录含来源与许可。音标只参与显示。自动朗读可能产生语音费用，默认关闭。
- Debug 与 Release 各 51 项测试通过，现有 Release 启动路径已更新。使用模拟语音及音频输出验证了弹窗和状态，真实语音质量待测。详见 [检查点](../checkpoints/selection.md)。
