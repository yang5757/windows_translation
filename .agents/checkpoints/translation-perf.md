# translation-perf · 翻译请求与首批译文

- DONE 基线 `93a5389`（第二阶段已合并提交），起始工作区干净。目标为合并同配置重复请求、比较分批与并发并逐批呈现首批译文，保持顺序、强制重译、局部失败重试与取消隔离。
- DONE `TranslationPipeline` 按翻译缓存键在单文档内合并重复段落并按原段落 ID 回填（含失败传播与强制重译路径）；并发同配置 `TranslateSelectionAsync` 共享单次在途调用，按引用计数隔离单方取消。
- DONE 多批流式场景启用首批前置限量（`Math.Clamp(MaxBatchChars / 3, 400, 700)`，单批短文与无逐批回调调用不拆分），默认并发 `MaxConcurrency` 由 `3` 调至 `4`；`DeepSeekTranslationProvider` 默认 `HttpClient` 启用 `SocketsHttpHandler` 连接池与 gzip/deflate/brotli 响应解压。
- DONE `TranslatedBlock.IsPending` 与 `TranslatedDocument.IsPartial` 支撑逐批快照：缓存命中先立刻发布首批视图，后续每完成非末批即发布一次；`AppCoordinator` 按当前 `cts` 与 `pipelineCompleted` 严格隔离取消和迟到回调；`OverlayWindow.UpdatePartialDocument` 在双语阅读器中保持 `VerticalOffset`、在原位模式跳过待译块避免遮挡原画面。

## 对照数据

在 .NET 9 Release 独立进程加载真实 `TranslationPipeline`、`DeepSeekTranslationProvider` 与 `FileBackedTranslationCache`，使用确定性模拟 HTTP 延迟（`120 ms + 0.18 ms/char`）各测 5 轮取中位数，另测 0 ms 本地开销验证序列化与缓存成本（本地均 ≤ 0.4 ms）。

| 场景 | 基线 HTTP / 发送项数 / 字符 | 改动后 HTTP / 发送项数 / 字符 | 基线首批 / 全部中位数 | 改动后首批 / 全部中位数 |
| --- | ---: | ---: | ---: | ---: |
| `CacheHit-24`（全命中） | 0 / 0 / 0 | 0 / 0 / 0 | 0.3 / 0.3 ms | 0.4 / 0.4 ms |
| `DuplicateBlocks-24`（8 唯一 ×3） | 1 / 24 / 1,524 | 1 / 8 / 508 | 404.7 / 404.7 ms | 216.7 / 216.7 ms |
| `LongArticle-24`（冷缓存，默认并发 3→4） | 3 / 24 / 5,271 | 4 / 24 / 5,271 | 442.8 / 442.8 ms | 200.8 / 448.4 ms |
| `LongArticle-24`（前 6 段命中缓存） | 3 / 18 / 3,957 | 3 / 18 / 3,957 | 444.4 / 444.4 ms | 0.1 / 446.0 ms |
| `Selection-2xConcurrent`（同配置双并发） | 2 请求 | 1 请求 | 154.12 ms | 153.19 ms |

- 分批 × 并发扫描（`LongArticle-24`，3 轮中位数）：保持 `MaxBatchChars = 1800` + 首批前置 + 并发 `4` 在 4 请求下取得首批 `209.9 ms` / 全部 `443.4 ms`；缩小到 `1200` 或 `900` 需 6–7 请求，全部完成反升至 `570.0–570.4 ms`。
- 取舍：已保存旧配置且保持 `MaxConcurrency = 3` 的用户在 5,271 字符边界长文上，首批仍降至 `209.9 ms`（-52.6%），但第 4 批落入第二波使全部完成升至 `573.8 ms`（+29.6%）；在设置页将并发调至 `4` 或对新安装默认值即消除该回退。

## 验证与限制

- Debug 与 Release 均执行 `dotnet build WindowsTranslation.sln -c <配置> --nologo` 与 `dotnet test WindowsTranslation.sln -c <配置> --no-build --nologo`：0 警告 0 错误，各 **64/64 通过**（新增 8 项测试覆盖重复去重回填、重复失败传播、逐批显示与局部失败单段重试、缓存立显与取消止发、并发划词复用与取消隔离、首批前置分批、中途取消半成品收敛与单段重译、全部取消后异常观测与重试）。
- 在独立 .NET 9 WPF Release 进程实测 `OverlayWindow`：双语阅读器首批显示 `翻译中 · 共 14 段 · 简体中文 · 缓存 0 · API 1`，待译块右键菜单不暴露“复制译文”，中途取消调用 `FinalizeCancelledPartial()` 后清除“翻译中”前缀，滚动到 `140.0` 后收到末批仍保持 `140.0`；原位模式首批仅渲染 3 个已译块，末批补齐全部 14 块。
- 未验证真实 DeepSeek 在线 API Key 下的公网 TTFT、真实限流（429）与多批吞吐波动；当前瓶颈已转移至第四阶段朗读首音与段间停顿。详见 [任务](../tasks/active.md)、[交接](../tasks/handoff.md) 与 [审计](../audit/translation-perf.tsv)。
