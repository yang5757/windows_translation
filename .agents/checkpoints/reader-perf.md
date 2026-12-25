# reader-perf · WPF 阅读器与搜索

- DONE 基线 `bea8eb0`（第四阶段已合并提交），起始工作区干净。目标为消除 `OnReaderSearchChanged` 每次输入引起的全文重建与配图重解码，优化长文开窗与朗读高亮分配，保持命中数、上下项导航、滚动位置与朗读定位一致。
- DONE `OverlayWindow.BuildTextCard` 改为首次 `MouseEnter` 懒加载 6 按钮悬停工具条、首次 `PreviewMouseRightButtonDown` 懒加载右键菜单，并冻结共享画刷。
- DONE `OnReaderSearchChanged` 增加 `120 ms` 防抖（清空搜索即时响应，`Enter` / `F3` / 上下按钮自动立即刷新防抖队列，避免导航到旧结果）；`ApplyReaderSearchFilter` 原地切换卡片与配图 `Visibility`、仅对命中段落局部切分 `Inlines` 高亮、复原时仅清理曾高亮过的段落，复用单个空结果提示。
- DONE `HighlightTtsBlock` 改为 O(1) 仅还原上一段与高亮当前段，并复用静态冻结画刷；顺手修正第四阶段单测 `NAudioTtsPlaybackController_PrefetchesNextSegmentAndRecordsTimings` 等待 `b-2` 时未等状态切到 `Playing` 的时序竞态。

## 对照数据

在 .NET 9 WPF Release 独立进程加载真实 `OverlayWindow` 与主题资源，使用 80 段双语长文 + 3 张 PNG 配图（共 83 张卡片，其中 20 段含关键词 `performance`），预热 1 轮后测 5 轮取中位数（`GC.GetAllocatedBytesForCurrentThread()` 测 UI 线程分配）：

| 操作 | 基线耗时（`bea8eb0`） | 改动后耗时 | 基线分配 | 改动后分配 |
| --- | ---: | ---: | ---: | ---: |
| 长文开窗（80 段 + 3 配图） | 82.04 ms | **33.77 ms**（-58.8%） | 9,115.0 KiB | **2,950.8 KiB**（-67.6%） |
| 10 步连续搜索（防抖合并） | 448.75 ms | **21.33 ms**（-95.2%） | 44,160.3 KiB | **2,949.2 KiB**（-93.3%） |
| 10 步逐次搜索（每步强刷，纯原地） | 448.75 ms | **299.22 ms**（-33.3%） | 44,160.3 KiB | **31,568.6 KiB**（-28.5%） |
| 清空搜索 | 85.08 ms | **9.89 ms**（-88.4%） | 9,232.5 KiB | **1,054.4 KiB**（-88.6%） |
| 滚动 40 步 | 3.02 ms | 2.98 ms | 136.8 KiB | 138.8 KiB |
| 朗读高亮 80 段 | 6.43 ms | **0.74 ms**（-88.5%） | 646.1 KiB | **25.9 KiB**（-96.0%） |

- 取舍说明：`120 ms` 搜索防抖在连续打字时会有最高 120 ms 视觉刷新延迟（清空搜索、按 `Enter`/`F3` 或点上下箭头会立即刷新，0 额外等待）。未引入虚拟化面板（`VirtualizingStackPanel` 会破坏跨段 `Run.BringIntoView()` 的精确搜索定位与变高卡片像素滚动），当前 80 段实测开窗 33.8 ms、滚动 2.98 ms 已无瓶颈。

## 验证与限制

- Debug 与 Release 均执行 `dotnet build WindowsTranslation.sln -c <配置> --nologo` 与 `dotnet test WindowsTranslation.sln -c <配置> --no-build --nologo`：0 警告 0 错误，各 **72/72 通过**。
- 独立 .NET 9 WPF Release 进程完成功能一致性核对（`PHASE5_PARITY_OK`）：命中数 `1/20`、防抖未触发时按下一项即时刷新停在 `1/20`、下项 `2/20`、上项 `1/20`、回绕 `20/20`、无命中 `0/0`、清空恢复全部 83 张卡片与配图、朗读高亮切换及清除。
- 同步修复用户实测反馈的两项覆盖层交互缺陷：`AppCoordinator` 在隐藏/清空覆盖层及目标窗关闭时停止覆盖层对应朗读（不打断独立划词弹窗朗读）；`OverlayWindow` 在双语阅读器与原位覆盖层可见期间注册全局 `Esc`（无焦点与鼠标穿透下均生效，打开搜索/菜单时优先清空搜索/关菜单，隐藏、关闭及打开划词/框选/设置窗时立即释放 `Esc`），已通过 .NET 9 WPF Release 实测（`OVERLAY_ESC_VERIFY_OK`）。
- 未覆盖 500+ 段超长文档或真实多屏高分屏下的视觉帧率采样；下一步进入第六阶段整机稳定性与回归。详见 [任务](../tasks/active.md)、[交接](../tasks/handoff.md) 与 [审计](../audit/reader-perf.tsv)。
