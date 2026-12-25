# stability-regression · 第六阶段整机稳定性与全计划回归总结

- DONE 总基线 `21385e4`，截至第五阶段提交 `60e7ce0`（分支 `codex/performance-optimization`）。本阶段完成缓存上限与资源释放审计、四组 OCR 复测、对照总基线的整机长跑采样及 Debug / Release 全量测试。
- DONE **资源与缓存审计及修复**：
  - 核查全仓库缓存与生命周期：`FileBackedTranslationCache`（5000 条 LRU）、`NAudioTtsPlaybackController` 音频缓存（16 MiB / 64 条 LRU，单条 4 MiB，Dispose 清空并拒写）、`OverlayWindow._positions`（30 条上限）、`TranslationPipeline._lastFrame`（弱引用）、`TranslationPipeline._inFlightSelections`（`finally` 移除）。
  - 修复两处遗漏：[AppCoordinator.cs](../../src/WindowsTranslation.App/Services/AppCoordinator.cs) 的 `Dispose()` 补齐对 `TranslationCache`（刷盘并释放定时器）与 `OcrEngineFactory`（释放 ONNX 原生会话）的释放；[OverlayWindow.xaml.cs](../../src/WindowsTranslation.App/Windows/OverlayWindow.xaml.cs) 将原位与阅读器边框缓存拆分为 `_inPlaceOriginalBorders` / `_readerOriginalBorders` 并在各自重绘时清空，消除长期自动跟随下的键累积。

## 整机对照基线 `21385e4`（.NET 9 WPF Release）

在独立 .NET 9 WPF Release 进程中分别编译运行基线 `21385e4`（临时分离工作树，测毕已移除）与当前工作区，使用真实 `Win32WindowCaptureService`、`WindowAutoFollowService`、`OverlayWindow`、`TranslationPipeline`、`DeepSeekTranslationProvider`（模拟延迟 `60 ms + 0.08 ms/char`）、`FileBackedTranslationCache` 与 `NAudioTtsPlaybackController`（模拟 TTS `60 ms` 首包 + `80 ms` 排空）：

| 场景 | 指标 | 总基线 `21385e4` | 当前版本（Phase 1–6） | 变化 |
| --- | --- | ---: | ---: | --- |
| 空闲自动跟随 6s | 进程 CPU | 437.5 ms | **218.8 ms** | **-50.0%** |
| 空闲自动跟随 6s | 私有内存 / 工作集 / 句柄 / Gen2 | 73.9 / 106.2 MiB / 628 (Δ0) / 0 | 73.5 / 104.7 MiB / 620 (Δ0) / 0 | 稳定无泄漏 |
| 连续翻译+搜索+朗读（10 轮） | 单轮耗时 中位 / P95 | 820.1 / 1076.0 ms | **296.6 / 701.9 ms** | **-63.8% / -34.8%** |
| 连续翻译+搜索+朗读（10 轮） | 5 步阅读器搜索中位 | 239.4 ms | **1.2 ms** | **-99.5%** |
| 连续翻译+搜索+朗读（10 轮） | 翻译 HTTP / TTS 请求数 | 10 / 30 | **5 / 3** | **-50% / -90%** |
| 连续翻译+搜索+朗读（10 轮） | 进程 CPU / Gen2 | 3671.9 ms / 3 | **1937.5 ms / 0** | **-47.2% / Gen2 归零** |
| 连续翻译+搜索+朗读（10 轮） | 私有内存 / 工作集 / 句柄 | 148.0 / 173.1 MiB / 656 | 141.8 / 164.3 MiB / 650 | 均低于基线 |
| 反复开关与取消恢复（12 轮） | 单轮耗时 中位 / P95 | 19.3 / 39.5 ms | 30.2 / 72.7 ms | 见下方回退说明 |
| 反复开关与取消恢复（12 轮） | 私有内存 / 工作集 / 句柄 / Gen2 | 140.4 / 163.4 MiB / 651 (Δ-5) / 1 | 147.6 / 169.3 MiB / 645 (Δ-5) / 1 | 无句柄泄漏 |

## 四组 OCR 复测（`tools/OcrBenchmark` Release `--verify`）

- **中英 PP-OCRv5（`ch_PP-OCRv5_rec_mobile.onnx`）**：
  - `desktop`（n=9）：中位 `643.1 ms`，CPU `1668.4 ms/op`，分配 `17.89 MiB/op`，Gen2 `6`，私有 `190.0 MiB`（9 框全部校验通过）。
  - `dark`（n=3）：中位 `915.3 ms`，CPU `2333.3 ms/op`，分配 `25.59 MiB/op`，Gen2 `2`，私有 `221.3 MiB`（13 框，暗色样本存在已知断行，未退化）。
  - `small`（n=3，短句切换）：首张 `200.2 ms`，中位 `174.2 ms`，CPU `411.5 ms/op`，分配 `6.84 MiB/op`，Gen2 `0`，私有 `247.1 MiB`（1 框）。
  - `mixed`（n=3）：中位 `134.9 ms`，CPU `359.4 ms/op`，分配 `4.42 MiB/op`，Gen2 `0`，私有 `262.8 MiB`（3 框）。
- **随包拉丁模型（`--latin --verify`，n=3）**：`desktop 556.0 ms / 158.4 MiB`、`dark 885.9 ms / 213.5 MiB`、`small 167.5 ms / 233.6 MiB`，全部通过。

## 全六阶段收益与回退项汇总

- **收益**：
  1. `ocr-perf`（`b045ad3`）：桌面 OCR 托管分配 `825.05 → 17.88 MiB/op`，进程私有内存 `760.3 → 263.0 MiB`，热耗时 `782.2 → 586.8 ms`，OCR 与版面共享单次解码。
  2. `follow-perf`（`93a5389`）：静止探测 PNG 编码 `33 → 0 次/12s`，探测耗时 `34.99 → 7.36 ms`，整窗截图 `34.23 → 13.62 ms`，框选按帧合并。
  3. `translation-perf`（`93e5c9a`）：重复段去重回填（24→8 项，耗时 `-46.5%`）、并发划词单飞（2→1 请求）、多批首批前置与逐批呈现（冷长文首批 `442.8 → 200.8 ms`，部分缓存首批 `444.4 → 0.1 ms`）。
  4. `tts-perf`（`bea8eb0`）：16 MiB/64 条参数区分音频缓存 + 下一段预取（段间 `186.1 → 0.1 ms`，4 段总时 `-33.0%`，重播请求 `-50%`）+ 240 ms 流式抖动预缓冲、三缓冲 180 ms 与硬件尾排空。
  5. `reader-perf`（`60e7ce0`）：卡片懒加载 + 120 ms 防抖原地搜索高亮 + O(1) 朗读高亮（80 段开窗 `-58.8%`、10 步搜索 `-95.2%` / 分配 `-93.3%`、朗读高亮 `-88.5%` / 分配 `-96.0%`），并修复关闭覆盖层停朗读与无焦点/穿透全局 `Esc`。
  6. `stability-regression`：补齐退出缓存刷盘/ONNX 释放与边框字典清理，整机连续循环中位 `-63.8%`、CPU `-47.2%`、空闲跟随 CPU `-50.0%`。
- **已知取舍与回退项**：
  - OCR 短句切换首张（~`195–200 ms`）较旧版略慢 ~10 ms，暗色样本仍有断行；
  - PNG 压缩等级 3 使单张截图字节数略增约 8.6%（仅内存驻留）；
  - 静止退避至 800 ms 增加极少数静止后首次变化探测等待；
  - 旧配置文件若固定 `MaxConcurrency = 3`，5k 字符边界长文因首批前置多出 1 批（调至默认 `4` 消除）；
  - 反复开关覆盖层因显隐时注册/反注册全局 `Esc` 热键使单次开关耗时增加 ~10 ms（换取无焦点/穿透下按 `Esc` 立即关闭）；
  - 240 ms 抖动预缓冲在首包小于 11.5 KB 的公网小分片流上增加极短起播缓冲时间，换取句内不卡顿。
- **模拟与真实服务边界**：本次长跑与 3/4 阶段吞吐均为本地模拟 HTTP/音频槽，OCR 与 WPF 渲染、Win32 捕获均为真实桌面执行；真实 DeepSeek 公网限流/TTFT、真实豆包 Seed TTS 3.0 音频听感及物理混合 DPI 多屏仍需用户在实机在线凭据环境下复核。
- **全量构建测试**：Debug 与 Release 均 `0 警告 0 错误`，**72/72 通过**。详见 [任务](../tasks/active.md)、[交接](../tasks/handoff.md) 与 [审计](../audit/stability-regression.tsv)。
