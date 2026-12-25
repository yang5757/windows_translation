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

## ocr-perf · 2026-12-23 性能优化交接

**第一阶段完成，剩余五个阶段。** 按 [任务清单](active.md) 依次推进自动跟随和截图、翻译请求、朗读、阅读器搜索、整机稳定性。目标是降低 CPU 和内存占用，缩短用户看到译文、听到朗读的等待时间，保持内容、位置与取消行为。

### 工作区与已完成项

- 分支 `codex/performance-optimization` 从 `main` 的 `21385e4` 开始。第一阶段 OCR 优化与基准工具已提交为 `b045ad3`。
- Capture 将 RapidOcrNet 从 1.0.2 固定到 4.2.0，关闭 ONNX CPU 内存池和算子内线程自旋，向推理传递取消令牌。检测与中英识别模型保持一致，随包方向模型有变化，两版均未启用方向分类。
- Core 的 `ILayoutAnalyzer` 和 `TranslationPipeline` 允许 OCR 与版面分析共用原图。Capture 的 `SkiaOcrFrame` 按请求释放，兼容降级包装和 WinRT。新增 `CaptureOcrLayoutTests` 用例检查复用和取消。详见 [决策](../memory/decisions.md) 与 [复盘](../memory/lessons.md)。
- 相关文件包括 [SkiaOcrFrame.cs](../../src/WindowsTranslation.Capture/Ocr/SkiaOcrFrame.cs)、[基准工具](../../tools/OcrBenchmark/)、[检查点](../checkpoints/ocr-perf.md) 和 [审计](../audit/ocr-perf.tsv)。基准源代码和汇总数据已保存，临时旧版程序已清理，逐次输出未归档。

### 已验证范围

- 三轮交替对照中，九行英文热识别中位耗时从 782.2 降至 586.8 ms，每次 CPU 时间从 2661.5 降至 1592.0 ms，托管分配从 825.05 降至 17.88 MiB。四组结束时基准进程私有内存从 760.3 降至 263.0 MiB。四组 26 个文字框的文本和坐标一致。
- 第一阶段 Debug、Release 各 53/53 通过，中途取消后同引擎可重试。运行 `dotnet run --project tools/OcrBenchmark -c Release -- --verify` 可复测当前版。基线重建、样本和统计口径见 [基准报告](../../tools/OcrBenchmark/README.md)，构建测试入口见 [检查点](../checkpoints/ocr-perf.md)。
- 注意短句切换首张慢了 10.8 ms，桌面九次热识别的 Gen2 回收由 3 次增至 6 次。暗色段落仍有断行。独立 OCR 基准仅覆盖解码和识别，整款应用长期驻留、远端翻译及朗读首音尚未测量。

### 从这里继续

先在当前工作区记录自动跟随的静止与滚动基线。开启自动重译时，`WindowAutoFollowService.OnContentPollTick` 的定时器间隔为 350 ms。满足探测条件时调用整窗捕获，`Win32WindowCaptureService.CaptureWholeWindow` 编码 PNG 后计算哈希，探测方只用成功标志和哈希。先让探测跳过编码，单独验证节省量和变化响应，再调整轮询策略。保留独立的 120 ms 窗口位置跟踪。

## app-icon · 2026-12-23 应用图标已接入 Release

- 提交 `3f68be9` 新增蓝紫双气泡「文 / A」图标，包含 [SVG 源图](../../src/WindowsTranslation.App/Resources/AppIcon.svg) 和 [多尺寸 ICO](../../src/WindowsTranslation.App/Resources/AppIcon.ico)。
- `WindowsTranslation.App.csproj` 将 ICO 设为程序图标并嵌入 WPF 资源。托盘、悬浮条和设置窗口共用该资源，已移除托盘运行时绘制「译」字的代码。ICO 包含 16–256 px 共 12 档，16、20、24 px 单独加粗。构建直接使用 ICO，修改 SVG 后需重新导出 ICO 并检查小尺寸。
- 旧版退出后，在仓库根目录运行 `dotnet build WindowsTranslation.sln -c Release --no-restore` 和 `dotnet test WindowsTranslation.sln -c Release --no-build`，构建零警告、零错误，53/53 通过。提取的程序图标、托盘图标和悬浮条渲染结果与预览版一致，设置窗口成功加载图标。
- 已从原路径 `src/WindowsTranslation.App/bin/Release/net9.0-windows10.0.19041.0/WindowsTranslation.App.exe` 启动并确认窗口正常响应。后续沿用此路径，`bin/IconPreview` 仅用于临时验证。
- [性能优化计划](active.md) 仍为第一阶段完成，剩余五个阶段。下次从第二阶段自动跟随与截图基线开始。

## selection · Esc 取消划词翻译

- 提交 `9e07857` 让未获得焦点的划词弹窗也能响应 Esc。弹窗关闭时释放按键，取消对应的翻译与朗读。跨进程验证、按键冲突和连续打开测试见 [划词检查点](../checkpoints/selection.md)。

## follow-perf · 2026-12-23 第二阶段完成

- `codex/performance-optimization` 从 `d976342` 继续。App 调整框选渲染和跟随调度，Capture 分离探测与编码，Core 按完整截图和识别设置复用分析，测试覆盖漏检、缓存和像素一致性。代码及记录保留在工作区，尚未提交。
- 原 Release 已更新并启动。两种配置各 56 项测试通过。[第二阶段检查点](../checkpoints/follow-perf.md) 包含数据、验证入口、延迟及 PNG 大小取舍。后续仍需在混合 DPI 多屏和用户实际拖动环境中确认手感。
- [性能计划](active.md) 完成 2/6。下一步测量翻译首批可见时间和请求数，区分缓存命中、重复段落、长文及划词场景。

## translation-perf · 2026-12-25 第三阶段完成

- `codex/performance-optimization` 从 `93a5389`（第二阶段已单笔提交）继续。Core 在 `TranslationPipeline` 合并文档内重复段落并按原 ID 回填，并发同配置划词共享在途调用且隔离取消，支持多批首批前置与逐批回调，默认 `MaxConcurrency` 调整为 `4`；Providers 为默认 `HttpClient` 启用连接池与响应解压；App 在 `AppCoordinator` 与 `OverlayWindow` 接入逐批渲染并保持阅读器滚动位置与取消隔离。代码及记录留在工作区，尚未提交。
- Debug 与 Release 均 0 警告 0 错误，各 64/64 测试通过，并完成 .NET 9 WPF Release 逐批渲染、待译右键菜单、取消收敛与滚动保持实测。对照数据、并发取舍与未验证项见 [第三阶段检查点](../checkpoints/translation-perf.md) 与 [审计](../audit/translation-perf.tsv)。
- [性能计划](active.md) 完成 3/6。下一步进入第四阶段：测量 `NAudioTtsPlaybackController` 请求、首个音频块、实际开播与段间停顿基线，再评估下一段预取和限量音频缓存。

## tts-perf · 2026-12-25 第四阶段完成

- `codex/performance-optimization` 从 `93e5c9a`（第三阶段已单笔提交）继续。Core 新增 `TtsSegmentTiming` 与 `TtsCacheStats`；Providers 在 `NAudioTtsPlaybackController` 增加分段计时、16 MiB/64 条按参数区分的 LRU PCM 缓存与代际隔离的下一段预取、240 ms 流式抖动预缓冲，升级 `NAudioWaveOutSink` 为三缓冲（180 ms）+ 10 ms 排空轮询 + 可取消硬件尾缓冲防截断，并为 `DoubaoTtsV3Provider` 默认 `HttpClient` 启用连接池。代码及记录留在工作区，尚未提交。
- Debug 与 Release 均 0 警告 0 错误，各 72/72 测试通过；3 轮模拟基准中段间停顿由 `186.1 ms` 降至 `0.1 ms`，4 段总时长由 `2537.9 ms` 降至 `1701.2 ms`，划词重播/重复弹窗请求减半且开播降至 `0.1 ms`。详见 [第四阶段检查点](../checkpoints/tts-perf.md) 与 [审计](../audit/tts-perf.tsv)。
- [性能计划](active.md) 完成 4/6。下一步进入第五阶段：以 `OverlayWindow.OnReaderSearchChanged` 为入口测量长文开窗、连续搜索、滚动与朗读高亮耗时和分配，减少每次输入引起的全文重建。

## reader-perf · 2026-12-25 第五阶段完成

- `codex/performance-optimization` 从 `bea8eb0`（第四阶段已单笔提交）继续。App 在 `OverlayWindow` 将卡片悬停工具条与右键菜单改为懒加载并冻结共享画刷，`OnReaderSearchChanged` 接入 `120 ms` 防抖（清空与 `Enter`/`F3` 即时刷新）和原地过滤/局部内联高亮，`HighlightTtsBlock` 改为 O(1) 更新并复用冻结画刷；并修复关闭/隐藏阅读器或原位覆盖层时停止覆盖层朗读及无焦点/穿透下全局 `Esc` 关闭（与划词/框选/设置窗让位协作）；同步修复 `ProvidersTests` 中一条预取测试的 `Playing` 状态等待竞态。代码及记录留在工作区，尚未提交。
- Debug 与 Release 均 0 警告 0 错误，各 72/72 测试通过；.NET 9 WPF Release 80 段 + 3 配图 5 轮中位：开窗 `82.04 → 33.77 ms`（分配 `-67.6%`）、10 步搜索 `448.75 → 21.33 ms`（分配 `-93.3%`）、清空搜索 `85.08 → 9.89 ms`、80 步朗读高亮 `6.43 → 0.74 ms`（分配 `-96.0%`），命中导航与配图恢复一致性通过。详见 [第五阶段检查点](../checkpoints/reader-perf.md) 与 [审计](../audit/reader-perf.tsv)。
- [性能计划](active.md) 完成 5/6。下一步进入第六阶段（收官）：对照总基线 `21385e4` 运行整机空闲、自动跟随、连续翻译朗读、反复开关与取消恢复，复测四组 OCR、暗色断行与短句切换并汇总全计划收益与测试。

## stability-regression · 2026-12-25 第六阶段完成（性能优化计划 6/6 收官）

- `codex/performance-optimization` 从 `60e7ce0` 继续，总基线 `21385e4`。审计全仓库缓存上限与生命周期，补齐 `AppCoordinator.Dispose()` 对 `TranslationCache` 与 `OcrEngineFactory` 的释放，拆分并按重绘清理 `OverlayWindow` 原位/阅读器边框字典。代码与收官记录留在工作区，尚未提交。
- 对照 `21385e4` 的 .NET 9 WPF Release 整机对比：空闲自动跟随 6s 进程 CPU `437.5 → 218.8 ms`（`-50.0%`）；10 轮连续翻译+搜索+朗读单轮中位 `820.1 → 296.6 ms`（`-63.8%`）、P95 `1076.0 → 701.9 ms`（`-34.8%`）、搜索中位 `239.4 → 1.2 ms`、CPU `3671.9 → 1937.5 ms`（`-47.2%`）、Gen2 `3 → 0`；12 轮反复开关与取消恢复句柄净变化 `-5`（无泄漏）。四组中英 PP-OCRv5 与拉丁模型 `--verify` 全通过。
- Debug 与 Release 均 0 警告 0 错误，各 72/72 测试通过。完整收益、回退项与模拟/真实服务边界见 [第六阶段检查点](../checkpoints/stability-regression.md) 与 [审计](../audit/stability-regression.tsv)。下一步可提交收官改动并按需合并 `codex/performance-optimization` 至 `main` 或执行在线 API 实机验收。

## input-translation · 2026-12-25 快捷输入翻译功能与暂停交接

- **分支与基准提交**：`codex/performance-optimization`（领先远端 `origin/codex/performance-optimization` 6 个本地提交，未推送）：
  - `93a5389` 第二阶段自动跟随与框选优化（`follow-perf`）
  - `93e5c9a` 第三阶段翻译去重、首批前置与逐批刷新（`translation-perf`）
  - `bea8eb0` 第四阶段 TTS 限量缓存、下一段预取与防卡顿预缓冲（`tts-perf`）
  - `60e7ce0` 第五阶段阅读器懒加载、防抖原地搜索、O(1) 朗读高亮及覆盖层停朗读/全局 `Esc` 修复（`reader-perf`）
  - `2cd41eb` 第六阶段整机稳定性审计修复与全计划 6/6 回归汇总（`stability-regression`）
  - `5741b2a` 新增快捷输入翻译弹窗功能（`input-translation`）
- **当前工作区状态**：所有产品代码、测试与 `README.md` 均已提交至 `5741b2a`；工作区仅保留本次 `/dev-reflect` 与 `/dev-handoff` 沉淀的 `.agents/` 文档改动（`.agents/memory/{lessons,decisions,project}.md`、`.agents/tasks/{active,handoff}.md`、`.agents/checkpoints/input-translation.md`），未自动提交。
- **已验证状态**：
  - `dotnet build` 与 `dotnet test`（Debug 与 Release）均 **0 警告 0 错误，72/72 通过**；Release 二进制 [WindowsTranslation.App.exe](../../src/WindowsTranslation.App/bin/Release/net9.0-windows10.0.19041.0/WindowsTranslation.App.exe) 已同步至 `5741b2a`，当前无运行中进程占用。
  - `tools/OcrBenchmark -c Release -- 9 --verify` 与 `--latin --verify` 通过；对照 `21385e4` 整机长跑通过（见 [stability-regression](../checkpoints/stability-regression.md)）；`OVERLAY_ESC_VERIFY_OK` 与 `INPUT_TRANSLATION_VERIFY_OK` 均在 .NET 9 WPF Release 实测通过。
- **尚未验证范围**：
  - 真实 DeepSeek API Key 公网翻译与 429 限流、真实豆包 Seed TTS 3.0 物理声卡流式听感（含 240 ms 抖动预缓冲与 180 ms 尾排空实际听感）；
  - 物理多屏混合 DPI 拖动框选与弹窗定位。
- **下一步可直接执行的操作**：
  1. 启动最新 Release 实测在线 API 闭环：`Ctrl+Alt+I` 输入翻译与朗读、`Esc` 关闭阅读器/原位覆盖层并停止朗读、豆包 TTS 3.0 连续流畅度；
  2. 获授权后将 `.agents/` 复盘交接记录提交、推送 `codex/performance-optimization` 至远端，并按需合并至 `main`。
