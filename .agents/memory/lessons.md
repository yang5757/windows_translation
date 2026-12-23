# 项目经验

只保留可复用且经验证的经验。每条写清触发条件、曾经的误判、有用的检查和回归测试位置。避免保存原始对话、凭据与个人偏好推断。

## 1. RapidOCR 在正向桌面截图上的默认参数陷阱（角度翻转 + 1024px 降采样）
- **触发条件**：使用 `RapidOcrNet` 识别高分辨率桌面窗口（1080p/2K/4K）或包含短数字（如 `2027`、`839`）的正向界面截图。
- **曾经的误判**：直接沿用 `RapidOcrOptions.Default`（`DoAngle=true`、`ImgResize=1024`、`BoxScoreThresh=0.5`），导致部分正向行被误判 180° 翻转（`2027`→`0272`、整行乱码），且大窗口小字被缩糊漏识。
- **已验证做法**：桌面正向场景关闭角度翻转（`DoAngle=false, MostAngle=false`），`ImgResize` 自适应至最高 `2400px`，小区域（`< 880px`）先做 `2×` CatmullRom 超分再反算坐标，检测阈值放宽至 `BoxScoreThresh=0.42, BoxThresh=0.25, UnClipRatio=1.75`。
- **验证位置**：`src/WindowsTranslation.Capture/Ocr/RapidOcrOnnxEngine.cs`、`tests/WindowsTranslation.Tests/CaptureOcrLayoutTests.cs`。

## 2. RapidOcrNet 内置词表为纯拉丁模型，遇中文界面会输出高置信度拉丁幻觉
- **触发条件**：仅依赖 NuGet 默认携带的 `latin_PP-OCRv5_rec_mobile_infer.onnx` 扫描中文或中英混排窗口。
- **曾经的误判**：以为高置信度过滤即可清除误识，实测拉丁模型会把汉字强行输出为高置信度（0.85~1.0）乱码英文。
- **已验证做法**：优先加载 PP-OCRv5 中英双语识别模型（`ch_PP-OCRv5_rec_mobile.onnx` + `ppocrv5_dict.txt`）；在仅剩拉丁模型兜底时，于 `FallbackOcrEngine` 并行运行 WinRT 中文 OCR 替换重叠 CJK 区域的拉丁幻觉。
- **验证位置**：`src/WindowsTranslation.Capture/Ocr/RapidOcrModelLocator.cs`、`src/WindowsTranslation.Capture/Ocr/FallbackOcrEngine.cs`、`tests/WindowsTranslation.Tests/CaptureOcrLayoutTests.cs`（`FallbackOcrEngine_MergeLatinRapidWithWinRtCjk_ReplacesChineseHallucinationsKeepsEnglish`）。

## 3. 版面分栏与段落合并不能依赖单行投影和固定行距比例
- **触发条件**：文章包含单行多图标栏（如点赞/评论/转发计数）、宽松行距（1.6x~1.8x）或中文首行缩进段落。
- **曾经的误判**：(1) 仅按左右元素数量判定垂直栏沟，导致单行社交图标栏触发假分栏并把通栏正文逐行切碎；(2) 使用固定 `0.52×` 或 `0.85×` 行高作为断段阈值，无法同时适配紧凑文章与宽松行距网页。
- **已验证做法**：分栏沟要求左右两侧各自至少存在 2 个独立垂直行且合并连续通栏段；段内行距改用当前栏正间距的 35% 分位数自适应估算，同时支持中文 2 字首行缩进合并。
- **验证位置**：`src/WindowsTranslation.Capture/Layout/SkiaLayoutAnalyzer.cs`、`tests/WindowsTranslation.Tests/CaptureOcrLayoutTests.cs`。

## 4. WPF `AllowsTransparency="True"` 全屏框选窗口必须设置非空命中背景
- **触发条件**：编写透明遮罩窗（如屏幕框选工具）且上层图形元素设置 `IsHitTestVisible="False"`。
- **曾经的误判**：根 `Grid` 未显式设置 `Background`（默认为 `null`），导致 WPF 将所有鼠标点击直接穿透到底层窗口，画框事件永远不触发。
- **已验证做法**：在接收鼠标事件的根容器设置 `Background="#01000000"`（视觉透明、命中 100% 有效）并处理 `LostMouseCapture`。
- **验证位置**：`src/WindowsTranslation.App/Windows/RegionSelectionWindow.xaml`、`src/WindowsTranslation.App/Windows/RegionSelectionWindow.xaml.cs`。

## 5. 火山引擎豆包语音合成 3.0 与旧版 V3 接口协议完全不同
- **触发条件**：接入控制台「语音合成 3.0（`Doubao-Seed-TTS-3.0`）」时沿用 `openspeech.bytedance.com/api/v3/tts/unidirectional` 与 `X-Api-Resource-Id`。
- **曾经的误判**：将「API V3」误等同于「语音合成 3.0 模型」，导致已开通 3.0 但未开通 1.0/2.0 的账号报 `45000030 requested resource not granted`。
- **已验证做法**：核实官方文档后按新端点 `POST https://voice.cn-beijing.volces.com/api/v3/text-to-speech/{voice_id}/streaming` + `X-Api-Key` + `model_id: doubao-seed-tts-3.0` + JSONL `ready/audio/final/error` 实现原生支持，并保留旧版路由兼容。
- **验证位置**：`src/WindowsTranslation.Providers/Tts/DoubaoTtsV3Provider.cs`、`tests/WindowsTranslation.Tests/ProvidersTests.cs`（`DoubaoTtsV3Provider_SeedTts3Protocol_Url_Headers_Body_JsonlAudioAndError`）。

## 6. Windows 桌面端重新编译前需确认目标构建产物未被运行中进程占用
- **触发条件**：用户已在桌面启动 `bin/Release/.../WindowsTranslation.App.exe` 时直接执行 `dotnet build -c Release`。
- **曾经的误判**：以为构建命令只是慢，实际 MSBuild 会因 exe 文件锁重试等待直至超时；若只重编 Debug，用户重开旧 Release 路径仍会跑老代码。
- **已验证做法**：构建前先检查 `Get-Process WindowsTranslation.App`，有占用时明确告知用户退出后再覆盖 Release，或显式区分 Debug/Release 更新状态。

## 7. 小图放大后可能拆散深色段落
- 同一份九行英文 WPF 样本在 879px 宽时曾返回 66 个片段，880px 时则返回 9 行。单行浅色截图测试没有暴露问题。
- 保留小图放大。识别结果存在大量短片段时按原尺寸重试，在保留足够文字且片段显著减少时选用重试结果。修复后深浅背景各五种宽度都准确识别九行。
- 回归入口为 `RapidOcr_DarkParagraphStaysReadableAcrossUpscaleThreshold`。换模型或调整检测尺寸时同时核对原始文本、片段数及阅读顺序。

## 8. 取消后仍可能收到 WPF 排队的进度回调
- 快速停止后两个翻译按钮可能再次被禁用。OCR 期间取消也曾由缓存路径报告完成。
- `AppCoordinator` 先撤销当前任务的更新权限，再请求取消。回调和清理均检查任务身份。回归时在捕获和识别阶段分别停止，等原任务返回后检查按钮及文案，再发起下一次翻译。

## 9. 悬浮条空闲收起需要区分键盘焦点和实际输入
- 点击按钮后控件可能一直保留键盘焦点。如果把持有焦点算成持续输入，用户移开鼠标后悬浮条仍不收起。
- 直接在键盘输入和鼠标进入时展开，下拉框打开、翻译或播放时延迟收起。Release 窗口启用空闲收起后，实测约 625 DIP 收到 85 DIP，移入鼠标恢复。回归应先点击再移出，覆盖焦点仍留在窗口内的情况。

## 10. 手动装配 WPF 窗口时留意应用启动回调
- 在同一进程创建项目 App 并手动构造测试用 AppCoordinator，运行 Dispatcher 后可能让启动逻辑再次注册全局快捷键。把默认键从 Ctrl+Alt+Q 换为 Ctrl+Alt+G 后，占用提示随默认值一起移动，旧默认值恢复可注册。
- 要测试单个协调器，使用基础 WPF Application 和项目 Styles/Theme.xaml 资源，配合隔离的设置存储。以此方式复测，两个组合均可注册。验证外部冲突时应显式用独立注册者占用测试键。

## 11. OCR 升级要同时看托管分配、进程内存和 CPU

- 升级识别库或调整推理参数时，先在独立 Release 进程固定样本、模型和线程数。交替运行新旧版本，分别记录首次、预热后、切换样本和连续运行的表现。逐框比对文字和坐标，再解释性能变化。
- 本次仅升级库时，桌面单次托管分配已降至 17.88 MiB，短句 CPU 时间却上升，四组结束时进程私有内存约 825 MiB。组合关闭 CPU 内存池和线程自旋后，组末私有内存降至 263.0 MiB。两项设置一起测量，无法单独归因。
- 热耗时改善也可能掩盖回退。切到短句时首张从 184.9 增至 195.7 ms，桌面九次热识别的 Gen2 回收从 3 次增至 6 次。135 次热识别期间出现内存回落，仍需在应用长跑中复测。详见 [基准报告](../../tools/OcrBenchmark/README.md) 和 [中间试验](../checkpoints/ocr-perf.md)。

## 12. 用阶段边界验证截图是否真的只解码一次

- 两次解码同一 PNG 也能得到相同布局，只比较最终文本和颜色无法检出重复解码。在测试专用的合成深色截图上保留副本，等 OCR 完成、布局开始时清空输入字节。旧路径二次解码失败，共用原图后背景颜色和文字块与独立解析副本一致。
- 修改 OCR 降级、缩放或位图释放时，复跑 [CaptureOcrLayoutTests](../../tests/WindowsTranslation.Tests/CaptureOcrLayoutTests.cs) 中的 `RapidOcr_FallbackWrapperReusesOriginalPixelsDuringLayout` 和 `OcrCancellation_DoesNotTriggerFallbackOrLayout`。此方法仅用于测试自有输入，生产截图可能仍由其他消费者使用。
