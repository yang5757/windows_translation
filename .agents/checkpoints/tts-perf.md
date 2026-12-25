# tts-perf · 朗读首音与段间停顿

- DONE 基线 `93e5c9a`（第三阶段已合并提交），起始工作区干净。目标为拆分计时请求、首音频块、开播与段间空隙，落地限量音频缓存与下一段预取，验证停止、跳段、切声源及关闭划词弹窗后不误播。
- DONE `TtsModels` 新增 `TtsSegmentTiming` 与 `TtsCacheStats`；`NAudioTtsPlaybackController` 逐段记录 `RequestDispatchMs`、`FirstAudioChunkMs`、`PlaybackStartMs`、`InterSegmentGapMs` 与 PCM 字节数，并通过 `SegmentTimingRecorded` / `LastSegmentTiming` / `GetCacheStats()` 暴露。
- DONE 新增限量 LRU PCM 音频缓存（默认上限 `16 MiB` / `64` 条，单条上限 `4 MiB`），按归一化端点、`ResourceId`、`Speaker`、`SampleRate`、`SpeechRate`、`LoudnessRate`、鉴权作用域哈希与裁剪后文本区分；回放缓存时先写入首段 `32 KiB` 并立即 `Start()`，再写余量，避免大段缓存阻塞在未启动的缓冲区上。
- DONE 连续文档播放在当前段流式接收完毕、进入 `WaitForDrainAsync` 前启动下一段预取（若已在缓存中则跳过）；预取仅缓存内存、绝不接触音频输出且链接当前代际取消令牌；流式播放增加 `240 ms` 抖动预缓冲（短音频流结束立即开播）；`NAudioWaveOutSink` 升级为三缓冲（`NumberOfBuffers = 3`、`DesiredLatency = 180 ms`）、排空轮询收紧至 `10 ms` 并在 `BufferedBytes == 0` 后等待可取消的 `180 ms` 硬件尾缓冲防截断尾音；`DoubaoTtsV3Provider` 默认 `HttpClient` 启用 `SocketsHttpHandler` 连接池（保持无压缩流式首包）。

## 对照数据

在 .NET 9 Release 独立进程使用 `NAudioTtsPlaybackController` 与确定性模拟 TTS/音频槽（首包 `180 ms` + 3 块 × `40 ms` 共 `48 KB`/段 + 播放排空 `350 ms`）各测 3 轮取中位数：

| 场景 | 基线请求数 | 改动后请求数 | 基线开播 / 段间中位数 | 改动后开播 / 段间中位数 |
| --- | ---: | ---: | ---: | ---: |
| `Selection-Manual`（冷 + 重播） | 2 | 1 | 184.9 / 重播 185.0 ms | 186.3 / 重播 **0.1 ms** |
| `Selection-Auto`（重复弹窗） | 2 | 1 | 186.5 / 重复 186.3 ms | 189.1 / 重复 **0.1 ms** |
| `Document-4Segs`（4 段冷播） | 4 | 4（预取 3/3 命中） | 首段 185.9 / 段间 **186.1 ms** / 总 **2537.9 ms** | 首段 184.2 / 段间 **0.1 ms** / 总 **1701.2 ms** |
| `Document-2Segs`（整文重播） | 4 | 2 | 重播首段 186.0 ms | 重播首段 **0.1 ms** |

- 内存与额外请求取舍：4 段测试缓存占用 `192,000 B`（约 `187.5 KiB`），严格受 `16 MiB` / `64` 条 LRU 上限约束并在 `Dispose()` 时清空；单段/划词朗读不触发预取（0 额外请求）；多段连播若用户在当前段排空中途主动停止，至多预取 1 个尚未播放的下一段（该段仅进入缓存供后续复用，绝不误播）。

## 验证与限制

- Debug 与 Release 均执行 `dotnet build WindowsTranslation.sln -c <配置> --nologo` 与 `dotnet test WindowsTranslation.sln -c <配置> --no-build --nologo`：0 警告 0 错误，各 **72/72 通过**（新增 8 项测试覆盖缓存参数隔离与字节上限驱逐、大段缓存先 `Start()` 再写余量且离线程播放、流式 `240 ms` 预缓冲门槛与短音频收尾开播、下一段预取与计时记录、`NextAsync` 复用已预取缓存与中途切音色/声源隔离、停止取消预取防误播、划词弹窗关闭后迟到音频不误播、空凭据安全）。
- 真实豆包 Seed TTS 3.0 公网首包延迟、真实声卡 `WaveOutEvent` 硬件缓冲排空及长音频播放仍待在线凭据与物理声卡环境复核；下一步进入第五阶段 WPF 阅读器与搜索。详见 [任务](../tasks/active.md)、[交接](../tasks/handoff.md) 与 [审计](../audit/tts-perf.tsv)。
